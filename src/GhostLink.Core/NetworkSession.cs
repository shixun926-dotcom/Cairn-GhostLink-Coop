using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace GhostLink
{
    /// <summary>
    /// 弱联机会话：对等（mesh）结构，无主机、无权威服务器。
    /// 每个端周期性把自己的姿态广播给已知对端；对端姿态经插值后交给渲染层。
    ///
    /// v2 变更：
    /// - Generation：每次 Start 自增，渲染层据此丢弃上一代会话的回调与幽灵；
    /// - 协议版本显式协商：版本不匹配时给出明确日志并拒绝，而不是静默丢包；
    /// - 状态包携带独立 stateSeq，接收方统计下行丢失率并经 Pong 回传，形成自适应速率的闭环；
    /// - 场景标签 (sceneId, visit)：跨场景或重进场景时清空该对端快照，避免插值拖影。
    ///
    /// 线程模型：接收线程只做收包、打时间戳、入队；所有状态变更都在调用 Poll() 的线程（Unity 主线程）完成。
    /// </summary>
    public sealed partial class NetworkSession : IDisposable
    {
        private struct RxPacket
        {
            public byte[] Data;
            public int Length;
            public IPEndPoint From;
            /// <summary>在接收线程中打的时间戳，避免主线程帧率量化引入额外滞后。</summary>
            public double ArrivalMs;
        }

        private const int MaxInbox = 256;
        private const int HelloAttemptBatches = 30;
        private const double HelloIntervalMs = 1200.0;
        private const double SweepIntervalMs = 500.0;
        private const int LossWindowSamples = 400;
        private const int MaxVersionRejectCache = 64;

        private readonly NetConfig _cfg;
        private readonly ILog _log;

        private readonly ConcurrentQueue<RxPacket> _inbox = new ConcurrentQueue<RxPacket>();
        private readonly Dictionary<uint, RemotePeer> _peers = new Dictionary<uint, RemotePeer>();
        private readonly HashSet<string> _versionRejected = new HashSet<string>();
        private readonly AdaptiveRateController _adaptive = new AdaptiveRateController();
        private List<RemotePeer> _peerView = new List<RemotePeer>();
        private readonly List<IPEndPoint> _manualTargets = new List<IPEndPoint>();
        private readonly HashSet<string> _manualAcked = new HashSet<string>();
        private readonly List<IPAddress> _localAddresses = new List<IPAddress>();

        private static readonly Random SharedRng = new Random();
        private static int _idCounter;

        private Socket _socket;
        private Thread _rxThread;
        private volatile bool _running;

        private uint _localId;
        private uint _seq;
        private ushort _stateSeq;

        private double _lastStateSend;
        private double _lastPingSend;
        private double _lastBeaconSend;
        private double _lastHelloSend;
        private double _lastSweep;
        private double _pendingPingSentMs;
        private int _helloSends;

        private int _tickRate;

        private bool _hasPose;
        private Vec3 _pos;
        private Quat _rot = Quat.Identity;
        private Vec3 _vel;
        private PlayerFlags _flags;

        private byte[] _ext;
        private byte[] _extBuilt;
        private SceneTag _extBuiltScene;
        private bool _hasExtBuiltScene;

        public NetworkSession(NetConfig config, ILog log)
        {
            _cfg = config ?? new NetConfig();
            _cfg.Sanitize();
            _log = log ?? NullLog.Instance;
            _tickRate = _cfg.tickRate;
        }

        public NetConfig Config
        {
            get { return _cfg; }
        }

        public uint LocalId
        {
            get { return _localId; }
        }

        public string LocalName
        {
            get { return _cfg.playerName; }
        }

        public int Port
        {
            get { return _cfg.port; }
        }

        public double NowMs
        {
            get { return Clock.NowMs; }
        }

        public bool IsRunning
        {
            get { return _running; }
        }

        /// <summary>会话世代号，每次 Start 自增。渲染层必须据此丢弃旧世代的回调与对象。</summary>
        public int Generation { get; private set; }

        /// <summary>当前实际发送频率（自适应开关关闭时等于配置值）。</summary>
        public int CurrentTickRate
        {
            get { return _tickRate; }
        }

        /// <summary>当前对端列表（每次增删都会重建，外部可安全遍历）。</summary>
        public IReadOnlyList<RemotePeer> Peers
        {
            get { return _peerView; }
        }

        /// <summary>在主线程（Poll 内）触发。</summary>
        public Action<RemotePeer> PeerJoined;

        /// <summary>在主线程（Poll 内）触发。</summary>
        public Action<RemotePeer> PeerLeft;

        // ------------------------------------------------------------------ 生命周期

        public void Start()
        {
            if (_running)
            {
                return;
            }

            _cfg.Sanitize();
            ResolvePlayerName();
            _localId = NewId();
            _stateSeq = 0;
            _seq = 0;
            _tickRate = _cfg.tickRate;
            _adaptive.Configure(_cfg.tickRate, _cfg.minTickRate, _cfg.maxTickRate);
            _versionRejected.Clear();

            CollectLocalAddresses();
            ParseManualTargets();

            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _socket.EnableBroadcast = true;
            _socket.ReceiveTimeout = 250;
            try { _socket.Bind(new IPEndPoint(IPAddress.Any, _cfg.port)); }
            catch { _socket.Dispose(); _socket = null; throw; }
            _hasPose = false;
            _helloSends = 0;
            _manualAcked.Clear();
            _lastHelloSend = _lastBeaconSend = _lastPingSend = _lastStateSend = _lastSweep = 0;

            Generation++;

            _running = true;
            _rxThread = new Thread(ReceiveLoop);
            _rxThread.IsBackground = true;
            _rxThread.Name = "GhostLink-RX";
            _rxThread.Start();

            _log.Info(string.Format(
                "会话启动 第{0}代 {1}#{2} 监听 0.0.0.0:{3} | tick={4}Hz(自适应{5} {6}-{7}) 插值={8:0}ms 发现={9} 手动对端={10} 协议v{11}",
                Generation, _cfg.playerName, _localId.ToString("x8"), _cfg.port,
                _tickRate, _cfg.adaptiveTick ? "开" : "关", _cfg.minTickRate, _cfg.maxTickRate,
                _cfg.interpDelayMs, _cfg.enableDiscovery ? "开" : "关", _manualTargets.Count, Protocol.Version));
        }

        /// <summary>playerName 为 "@auto" 或缺省时取机器名，避免多人默认同名难以分辨。</summary>
        private void ResolvePlayerName()
        {
            if (!string.IsNullOrEmpty(_cfg.playerName) && _cfg.playerName != "@auto")
            {
                return;
            }
            string auto = Environment.MachineName;
            if (string.IsNullOrEmpty(auto))
            {
                auto = "Climber";
            }
            if (auto.Length > 24)
            {
                auto = auto.Substring(0, 24);
            }
            _cfg.playerName = auto;
        }

        public void Stop()
        {
            if (!_running)
            {
                return;
            }
            _running = false;

            try
            {
                byte[] bye = new byte[Protocol.HeaderSize];
                Protocol.WriteHeader(bye, MessageType.Bye, _localId, Seq());
                for (int i = 0; i < _peerView.Count; i++)
                {
                    if (_peerView[i].Endpoint != null)
                    {
                        SendTo(bye, _peerView[i].Endpoint);
                    }
                }
            }
            catch (Exception e)
            {
                _log.Debug("发送 Bye 失败: " + e.Message);
            }

            try
            {
                if (_socket != null)
                {
                    _socket.Close();
                }
            }
            catch (Exception)
            {
                // 关闭期异常无需处理
            }

            _socket = null;
            if (_rxThread != null && _rxThread != Thread.CurrentThread) _rxThread.Join();
            _rxThread = null;
            RxPacket discarded;
            while (_inbox.TryDequeue(out discarded)) { }
            if (RoomMode) LeaveRoom();
            _hasPose = false;
            Generation++;
            _peers.Clear();
            _peerView = new List<RemotePeer>();
            _log.Info("会话已停止");
        }

        public void Dispose()
        {
            Stop();
        }

        // ------------------------------------------------------------------ 主循环

        /// <summary>
        /// 由宿主每帧调用。负责处理入站队列、按当前速率发包、调节速率、清理超时对端。
        /// </summary>
        public void Poll()
        {
            if (!_running)
            {
                return;
            }

            ProcessInbox();
            PollRooms();
            if (RoomMode && RoomId == Guid.Empty) return;
            double now = Clock.NowMs;

            if (now - _lastStateSend >= 1000.0 / _tickRate)
            {
                SendState();
                _lastStateSend = now;
            }

            if (now - _lastPingSend >= 1000.0)
            {
                SendPing(now);
                _lastPingSend = now;
            }

            if (_cfg.enableDiscovery && now - _lastBeaconSend >= _cfg.discoveryIntervalMs)
            {
                SendBeacon();
                _lastBeaconSend = now;
            }

            if (_manualTargets.Count > 0 && now - _lastHelloSend >= HelloIntervalMs)
            {
                SendHellos();
                _lastHelloSend = now;
            }

            if (now - _lastSweep >= SweepIntervalMs)
            {
                Sweep(now);
                _lastSweep = now;
            }

            UpdateRate(now);
        }

        /// <summary>
        /// 提交本端姿态。Unity 侧每帧调用；未调用则不发状态包。
        /// scene 为 null 时状态包不带场景标签（单场景游戏可一直传 null）。
        /// </summary>
        public void SetLocalPose(Vec3 pos, Quat rot, Vec3 vel, PlayerFlags flags, SceneTag? scene = null, byte[] ext = null)
        {
            _pos = pos;
            _rot = rot;
            _vel = vel;
            _flags = flags;

            bool extChanged = !ReferenceEquals(_ext, ext);
            _ext = ext;

            if (scene.HasValue)
            {
                if (extChanged || !_hasExtBuiltScene || !_extBuiltScene.SameVisit(scene.Value))
                {
                    _extBuilt = Tlv.Concat(Tlv.BuildSceneTag(scene.Value), ext);
                    _extBuiltScene = scene.Value;
                    _hasExtBuiltScene = true;
                }
            }
            else if (extChanged || _hasExtBuiltScene)
            {
                _extBuilt = ext;
                _hasExtBuiltScene = false;
            }

            _hasPose = true;
        }

        public void ClearLocalPose()
        {
            _hasPose = false;
        }

        // ------------------------------------------------------------------ 速率

        private void UpdateRate(double now)
        {
            if (!_cfg.adaptiveTick || _peerView.Count == 0)
            {
                return;
            }

            float lossSum = 0f;
            float rttSum = 0f;
            int n = 0;
            for (int i = 0; i < _peerView.Count; i++)
            {
                RemotePeer p = _peerView[i];
                if (p.AgeMs(now) > 3000.0)
                {
                    continue;
                }
                lossSum += p.ReportedLoss;
                rttSum += p.RttMs;
                n++;
            }
            if (n == 0)
            {
                return;
            }

            double avgLoss = lossSum / n;
            double avgRtt = rttSum / n;

            int newTick;
            if (_adaptive.Update(now, avgLoss, avgRtt, out newTick))
            {
                _tickRate = newTick;
                _log.Info(string.Format(
                    "发送速率调整为 {0}Hz（上行丢包 {1:0.0}%，平均 RTT {2:0}ms）",
                    newTick, avgLoss * 100.0, avgRtt));
            }
        }

        // ------------------------------------------------------------------ 接收

        private void ReceiveLoop()
        {
            byte[] buffer = new byte[Protocol.MaxDatagram];
            EndPoint remote = new IPEndPoint(IPAddress.Any, 0);

            while (_running)
            {
                try
                {
                    Socket s = _socket;
                    if (s == null)
                    {
                        break;
                    }
                    int n = s.ReceiveFrom(buffer, ref remote);
                    if (n <= 0)
                    {
                        continue;
                    }
                    if (_inbox.Count > MaxInbox)
                    {
                        continue;
                    }
                    byte[] copy = new byte[n];
                    Array.Copy(buffer, copy, n);
                    RxPacket pkt = new RxPacket();
                    pkt.Data = copy;
                    pkt.Length = n;
                    pkt.From = (IPEndPoint)remote;
                    pkt.ArrivalMs = Clock.NowMs;
                    _inbox.Enqueue(pkt);
                }
                catch (SocketException e)
                {
                    if (e.SocketErrorCode == SocketError.TimedOut || e.SocketErrorCode == SocketError.WouldBlock)
                    {
                        continue;
                    }
                    if (!_running)
                    {
                        break;
                    }
                    _log.Debug("接收异常: " + e.SocketErrorCode);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception e)
                {
                    if (!_running)
                    {
                        break;
                    }
                    _log.Warn("接收线程异常: " + e.Message);
                }
            }
        }

        private void ProcessInbox()
        {
            RxPacket pkt;
            while (_inbox.TryDequeue(out pkt))
            {
                try
                {
                    Handle(pkt);
                }
                catch (Exception e)
                {
                    _log.Warn("处理报文异常: " + e.Message);
                }
            }
        }

        private void Handle(RxPacket pkt)
        {
            if (RoomMode && !UnwrapRoom(ref pkt)) return;
            PacketHeader h;
            if (!Protocol.TryReadHeader(pkt.Data, pkt.Length, out h))
            {
                return;
            }

            // 自身回环（广播可能被本机收到）
            if (h.SenderId == _localId)
            {
                return;
            }

            // 版本不匹配：明确拒绝并给出原因，而不是静默丢包
            if (h.Version != Protocol.Version)
            {
                NoteVersionMismatch(pkt.From, h.Version);
                return;
            }

            double now = pkt.ArrivalMs;
            RemotePeer known;
            if (_peers.TryGetValue(h.SenderId, out known) && !known.Endpoint.Equals(pkt.From)
                && (RoomMode || !_cfg.allowEndpointMigration ||
                    (h.Type != MessageType.Hello && h.Type != MessageType.HelloAck))) return;

            switch (h.Type)
            {
                case MessageType.Beacon:
                case MessageType.Hello:
                {
                    string name;
                    ushort port;
                    ushort features;
                    ushort version;
                    if (!Protocol.TryParseIdentity(pkt.Data, pkt.Length, out name, out port, out features, out version))
                    {
                        return;
                    }
                    if (version != 0 && version != Protocol.Version)
                    {
                        NoteVersionMismatch(pkt.From, version);
                        return;
                    }

                    RemotePeer peer = EnsurePeer(h.SenderId, pkt.From, name, features, version, now);
                    if (peer == null)
                    {
                        return;
                    }

                    Touch(peer, pkt, now);
                    _manualAcked.Add(pkt.From.ToString());

                    byte[] ack = Protocol.BuildIdentity(
                        MessageType.HelloAck, _localId, Seq(), _cfg.playerName, (ushort)_cfg.port, Protocol.FeaturesAll);
                    SendTo(ack, pkt.From);
                    break;
                }

                case MessageType.HelloAck:
                {
                    string name;
                    ushort port;
                    ushort features;
                    ushort version;
                    if (!Protocol.TryParseIdentity(pkt.Data, pkt.Length, out name, out port, out features, out version))
                    {
                        return;
                    }
                    if (version != 0 && version != Protocol.Version)
                    {
                        NoteVersionMismatch(pkt.From, version);
                        return;
                    }

                    RemotePeer peer = EnsurePeer(h.SenderId, pkt.From, name, features, version, now);
                    if (peer == null)
                    {
                        return;
                    }

                    Touch(peer, pkt, now);
                    _manualAcked.Add(pkt.From.ToString());
                    // 不回 ACK，避免无限应答
                    break;
                }

                case MessageType.State:
                {
                    RemotePeer peer;
                    if (!_peers.TryGetValue(h.SenderId, out peer)) return;

                    Vec3 pos;
                    Vec3 vel;
                    Quat rot;
                    PlayerFlags flags;
                    ushort stateSeq;
                    byte[] ext;
                    if (!Protocol.TryParseState(pkt.Data, pkt.Length, out pos, out rot, out vel, out flags, out stateSeq, out ext))
                    {
                        return;
                    }

                    if (!Finite(pos.X) || !Finite(pos.Y) || !Finite(pos.Z) ||
                        !Finite(vel.X) || !Finite(vel.Y) || !Finite(vel.Z)) return;
                    int advance = unchecked((ushort)(stateSeq - peer.LastStateSeq));
                    if (peer.HasStateSeq && (advance == 0 || advance >= 32768)) return;
                    Touch(peer, pkt, now);
                    TrackStateLoss(peer, stateSeq);

                    SceneTag scene;
                    bool hasScene = Tlv.TryReadSceneTag(ext, out scene);
                    if (hasScene)
                    {
                        // 跨场景或重进场景：清空历史快照，避免插值跨越两个场景
                        if (peer.HasScene && !peer.Scene.SameVisit(scene))
                        {
                            peer.Buffer.Clear();
                            _log.Debug("对端场景切换 " + peer.Name + "：" + peer.Scene + " -> " + scene + "，已清空快照");
                        }
                        peer.Scene = scene;
                        peer.HasScene = true;
                    }

                    Snapshot s = new Snapshot();
                    s.RecvMs = now;
                    s.Pos = pos;
                    s.Rot = rot;
                    s.Vel = vel;
                    s.Flags = flags;
                    s.Ext = ext;
                    s.Scene = scene;
                    s.HasScene = hasScene;
                    peer.Buffer.Push(s);
                    peer.StatePackets++;
                    break;
                }

                case MessageType.Ping:
                {
                    uint token;
                    if (!Protocol.TryParseToken(pkt.Data, pkt.Length, out token))
                    {
                        return;
                    }
                    RemotePeer peer;
                    _peers.TryGetValue(h.SenderId, out peer);
                    if (peer != null)
                    {
                        Touch(peer, pkt, now);
                    }

                    // 回传"我漏掉了你多少状态包"，供对端调节发送速率
                    float measured = peer != null ? peer.MeasuredLoss : 0f;
                    int permille = (int)Math.Round(measured * 1000.0);
                    if (permille < 0)
                    {
                        permille = 0;
                    }
                    if (permille > 255)
                    {
                        permille = 255;
                    }

                    byte[] pong = Protocol.BuildPong(_localId, Seq(), token, (byte)permille);
                    SendTo(pong, pkt.From);
                    break;
                }

                case MessageType.Pong:
                {
                    uint token;
                    byte lossPermille;
                    if (!Protocol.TryParsePong(pkt.Data, pkt.Length, out token, out lossPermille))
                    {
                        return;
                    }
                    RemotePeer peer;
                    if (!_peers.TryGetValue(h.SenderId, out peer))
                    {
                        return;
                    }
                    if (token != unchecked((uint)(long)_pendingPingSentMs)) return;
                    Touch(peer, pkt, now);
                    float sample = (float)Math.Max(0.0, now - _pendingPingSentMs);
                    // 指数平滑：单次尖峰（对端掉帧、GC、系统调度）不应直接触发降速
                    peer.RttMs = peer.RttMs <= 0f ? sample : peer.RttMs * 0.75f + sample * 0.25f;
                    peer.ReportedLoss = lossPermille / 1000f;
                    break;
                }

                case MessageType.Bye:
                {
                    if (RoomMode && !IsRoomHost && _roomHost != null && _roomHost.Equals(pkt.From))
                    { LeaveRoom(); RoomStatus = "房主已关闭房间"; }
                    else RemovePeer(h.SenderId, "收到退出报文");
                    break;
                }
            }
        }

        private void NoteVersionMismatch(IPEndPoint from, int remoteVersion)
        {
            if (_versionRejected.Count > MaxVersionRejectCache)
            {
                _versionRejected.Clear();
            }
            string key = from == null ? "?" : from.ToString();
            if (_versionRejected.Add(key))
            {
                _log.Warn("协议版本不匹配：对端 v" + remoteVersion + "，本端 v" + Protocol.Version + "，已拒绝 " + key);
            }
        }

        private static void Touch(RemotePeer peer, RxPacket pkt, double now)
        {
            peer.LastRecvMs = now;
            peer.PacketsReceived++;
            peer.BytesReceived += pkt.Length;
        }

        /// <summary>以 stateSeq 的间隔估算应有包数，统计下行丢失率。</summary>
        private static void TrackStateLoss(RemotePeer peer, ushort stateSeq)
        {
            if (!peer.HasStateSeq)
            {
                peer.HasStateSeq = true;
                peer.StatesExpected++;
                peer.StatesReceived++;
            }
            else
            {
                int gap = unchecked((ushort)(stateSeq - peer.LastStateSeq));
                if (gap == 0)
                {
                    // 重复包，不计入
                }
                else if (gap < 200)
                {
                    peer.StatesExpected += gap;
                    peer.StatesReceived++;
                }
                else
                {
                    // 长间隔（断流或重启），重置窗口
                    peer.StatesExpected = 1;
                    peer.StatesReceived = 1;
                }
            }
            peer.LastStateSeq = stateSeq;
            peer.RecomputeMeasuredLoss();
        }

        // ------------------------------------------------------------------ 对端表

        private RemotePeer EnsurePeer(uint id, IPEndPoint from, string name, ushort features, ushort protocolVersion, double now)
        {
            if (RoomMode && !IsRoomHost && !_roomAllowed.Contains(from.ToString())) return null;
            RemotePeer peer;
            if (_peers.TryGetValue(id, out peer))
            {
                if (peer.Endpoint == null || !peer.Endpoint.Equals(from))
                {
                    if (!_cfg.allowEndpointMigration)
                    {
                        _log.Warn("对端 " + peer.Name + " 地址变化被拒绝（allowEndpointMigration=false）：" + from);
                        return null;
                    }
                    _log.Info("对端地址迁移 " + peer.Name + "：" + peer.Endpoint + " -> " + from);
                    peer.Endpoint = from;
                }
                if (!string.IsNullOrEmpty(name))
                {
                    peer.Name = name;
                }
                peer.Features = features;
                if (protocolVersion != 0)
                {
                    peer.ProtocolVersion = protocolVersion;
                }
                return peer;
            }

            if (_peers.Count >= _cfg.maxPeers)
            {
                if (RoomMode && IsRoomHost) SendRoomRejection(from);
                _log.Warn("已达 maxPeers 上限(" + _cfg.maxPeers + ")，忽略新对端 " + from);
                return null;
            }

            peer = new RemotePeer(32);
            peer.Id = id;
            peer.Name = string.IsNullOrEmpty(name) ? "peer-" + id.ToString("x4") : name;
            peer.Endpoint = from;
            peer.Features = features;
            peer.ProtocolVersion = protocolVersion;
            peer.FirstSeenMs = now;
            peer.LastRecvMs = now;

            _peers.Add(id, peer);
            RebuildPeerView();
            _log.Info("对端加入：" + peer + "（协议 v" + protocolVersion + "，能力 0x" + features.ToString("x4") + "）");

            Action<RemotePeer> joined = PeerJoined;
            if (joined != null)
            {
                joined(peer);
            }
            return peer;
        }

        private void RemovePeer(uint id, string reason)
        {
            RemotePeer peer;
            if (!_peers.TryGetValue(id, out peer))
            {
                return;
            }
            _peers.Remove(id);
            RebuildPeerView();
            _log.Info("对端离开：" + peer + "（" + reason + "）");

            Action<RemotePeer> left = PeerLeft;
            if (left != null)
            {
                left(peer);
            }
        }

        private void Sweep(double now)
        {
            List<uint> expired = null;
            foreach (KeyValuePair<uint, RemotePeer> kv in _peers)
            {
                RemotePeer p = kv.Value;
                if (now - p.LastRecvMs > _cfg.peerTimeoutMs)
                {
                    if (expired == null)
                    {
                        expired = new List<uint>();
                    }
                    expired.Add(kv.Key);
                    continue;
                }

                // 滑动窗口：样本过多时重置，使丢失率反映近期链路状态
                if (p.StatesExpected > LossWindowSamples)
                {
                    p.ResetLossWindow();
                    p.RecomputeMeasuredLoss();
                }
            }

            if (expired == null)
            {
                return;
            }

            for (int i = 0; i < expired.Count; i++)
            {
                RemovePeer(expired[i], "超时 " + _cfg.peerTimeoutMs + "ms");
            }
        }

        private void RebuildPeerView()
        {
            List<RemotePeer> list = new List<RemotePeer>(_peers.Values);
            list.Sort(delegate (RemotePeer a, RemotePeer b) { return a.FirstSeenMs.CompareTo(b.FirstSeenMs); });
            _peerView = list;
        }

        // ------------------------------------------------------------------ 发送

        private void SendState()
        {
            if (!_hasPose || _peerView.Count == 0)
            {
                return;
            }

            _stateSeq++;
            byte[] pkt = Protocol.BuildState(_localId, Seq(), _stateSeq, _pos, _rot, _vel, _flags, _extBuilt);
            for (int i = 0; i < _peerView.Count; i++)
            {
                IPEndPoint ep = _peerView[i].Endpoint;
                if (ep != null)
                {
                    SendTo(pkt, ep);
                }
            }
        }

        private void SendPing(double now)
        {
            if (_peerView.Count == 0)
            {
                return;
            }
            _pendingPingSentMs = now;
            uint token = unchecked((uint)(long)now);
            byte[] pkt = Protocol.BuildPing(_localId, Seq(), token);
            for (int i = 0; i < _peerView.Count; i++)
            {
                IPEndPoint ep = _peerView[i].Endpoint;
                if (ep != null)
                {
                    SendTo(pkt, ep);
                }
            }
        }

        private void SendBeacon()
        {
            if (RoomMode || !_cfg.enableDiscovery)
            {
                return;
            }

            byte[] pkt = Protocol.BuildIdentity(
                MessageType.Beacon, _localId, Seq(), _cfg.playerName, (ushort)_cfg.port, Protocol.FeaturesAll);

            List<IPEndPoint> targets = BuildBroadcastEndpoints();
            for (int i = 0; i < targets.Count; i++)
            {
                SendTo(pkt, targets[i]);
            }
        }

        private void SendHellos()
        {
            if (_helloSends >= HelloAttemptBatches)
            {
                return;
            }
            _helloSends++;

            byte[] pkt = Protocol.BuildIdentity(
                MessageType.Hello, _localId, Seq(), _cfg.playerName, (ushort)_cfg.port, Protocol.FeaturesAll);

            for (int i = 0; i < _manualTargets.Count; i++)
            {
                IPEndPoint ep = _manualTargets[i];
                if (_manualAcked.Contains(ep.ToString()))
                {
                    continue;
                }
                SendTo(pkt, ep);
            }
        }

        private void SendTo(byte[] data, IPEndPoint ep)
        {
            if (RoomMode)
            {
                if (RoomId == Guid.Empty) return;
                byte[] wrapped = new byte[data.Length + 20];
                wrapped[0]=71; wrapped[1]=76; wrapped[2]=82; wrapped[3]=2;
                Array.Copy(RoomId.ToByteArray(), 0, wrapped, 4, 16);
                Array.Copy(data, 0, wrapped, 20, data.Length);
                data = wrapped;
            }
            Socket s = _socket;
            if (s == null)
            {
                return;
            }
            try
            {
                s.SendTo(data, 0, data.Length, SocketFlags.None, ep);
            }
            catch (SocketException e)
            {
                _log.Debug("发送失败 " + ep + "：" + e.SocketErrorCode);
            }
            catch (ObjectDisposedException)
            {
                // 关闭中
            }
        }

        private List<IPEndPoint> BuildBroadcastEndpoints()
        {
            List<IPEndPoint> list = new List<IPEndPoint>();
            list.Add(new IPEndPoint(IPAddress.Broadcast, _cfg.port));

            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface ni = nics[i];
                    if (ni.OperationalStatus != OperationalStatus.Up)
                    {
                        continue;
                    }
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }

                    IPInterfaceProperties props = ni.GetIPProperties();
                    if (props == null || props.UnicastAddresses == null)
                    {
                        continue;
                    }

                    for (int j = 0; j < props.UnicastAddresses.Count; j++)
                    {
                        UnicastIPAddressInformation ua = props.UnicastAddresses[j];
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                        {
                            continue;
                        }
                        if (ua.IPv4Mask == null)
                        {
                            continue;
                        }

                        byte[] ip = ua.Address.GetAddressBytes();
                        byte[] mask = ua.IPv4Mask.GetAddressBytes();
                        if (ip.Length != 4 || mask.Length != 4)
                        {
                            continue;
                        }

                        byte[] bc = new byte[4];
                        for (int k = 0; k < 4; k++)
                        {
                            bc[k] = (byte)(ip[k] | (byte)~mask[k]);
                        }

                        IPEndPoint ep = new IPEndPoint(new IPAddress(bc), _cfg.port);
                        if (!list.Contains(ep))
                        {
                            list.Add(ep);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                _log.Debug("枚举网卡失败：" + e.Message);
            }

            return list;
        }

        // ------------------------------------------------------------------ 工具

        private uint NewId()
        {
            // 同一进程内多实例（仿真）必须互不相同：共享随机数 + 递增计数器混合
            int salt = System.Threading.Interlocked.Increment(ref _idCounter);
            uint id = 0;
            while (id == 0)
            {
                lock (SharedRng)
                {
                    id = (uint)SharedRng.Next(1, int.MaxValue) ^ (uint)(salt * 2654435761u);
                }
            }
            return id;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private uint Seq()
        {
            _seq++;
            return _seq;
        }

        private void CollectLocalAddresses()
        {
            _localAddresses.Clear();
            _localAddresses.Add(IPAddress.Loopback);
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    IPInterfaceProperties props = nics[i].GetIPProperties();
                    if (props == null || props.UnicastAddresses == null)
                    {
                        continue;
                    }
                    for (int j = 0; j < props.UnicastAddresses.Count; j++)
                    {
                        IPAddress a = props.UnicastAddresses[j].Address;
                        if (a.AddressFamily == AddressFamily.InterNetwork && !_localAddresses.Contains(a))
                        {
                            _localAddresses.Add(a);
                        }
                    }
                }
            }
            catch (Exception)
            {
                // 忽略：仅用于自检过滤
            }
        }

        private bool IsLocalEndpoint(IPEndPoint ep)
        {
            if (ep == null)
            {
                return false;
            }
            for (int i = 0; i < _localAddresses.Count; i++)
            {
                if (_localAddresses[i].Equals(ep.Address))
                {
                    return true;
                }
            }
            return false;
        }

        private void ParseManualTargets()
        {
            _manualTargets.Clear();
            _manualAcked.Clear();
            _helloSends = 0;

            for (int i = 0; i < _cfg.manualPeers.Length; i++)
            {
                string raw = _cfg.manualPeers[i];
                if (string.IsNullOrEmpty(raw))
                {
                    continue;
                }
                raw = raw.Trim();
                if (raw.Length == 0)
                {
                    continue;
                }

                string host = raw;
                int port = _cfg.port;
                int colon = raw.LastIndexOf(':');
                if (colon > 0 && colon == raw.IndexOf(':') && colon < raw.Length - 1)
                {
                    host = raw.Substring(0, colon);
                    int parsed;
                    if (int.TryParse(raw.Substring(colon + 1), out parsed) && parsed > 0 && parsed <= 65535)
                    {
                        port = parsed;
                    }
                }

                IPAddress addr;
                if (!IPAddress.TryParse(host, out addr))
                {
                    _log.Warn("手动对端地址无法解析，已跳过：" + raw);
                    continue;
                }

                IPEndPoint ep = new IPEndPoint(addr, port);
                if (port == _cfg.port && IsLocalEndpoint(ep))
                {
                    _log.Warn("手动对端指向本机自身，已跳过：" + raw);
                    continue;
                }
                _manualTargets.Add(ep);
            }
        }
    }
}

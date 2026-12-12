using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace GhostLink
{
    public sealed class LanRoom
    {
        public Guid Id;
        public string Name;
        public IPEndPoint Host;
        public int Players;
        public int Capacity;
        internal double Seen;
    }

    public sealed partial class NetworkSession
    {
        // Opt-in preserves the original simulation protocol. Unity always enables rooms.
        public bool RoomMode { get; set; }
        public Guid RoomId { get; private set; }
        public string RoomName { get; private set; } = "";
        public bool IsRoomHost { get; private set; }
        public string RoomStatus { get; private set; } = "请选择创建或加入房间";
        public IReadOnlyList<LanRoom> Rooms => _rooms;
        private readonly List<LanRoom> _rooms = new List<LanRoom>();
        private readonly HashSet<string> _roomAllowed = new HashSet<string>();
        private IPEndPoint _roomHost;
        private IPEndPoint _searchTarget;
        private double _roomSeen, _lastRoomPoll;
        private uint _rosterSequence, _lastRosterSequence;
        private bool _hasRosterSequence;
        public bool IsRoomConnected => IsRoomHost || (RoomId != Guid.Empty && _peerView.Exists(p => p.Endpoint.Equals(_roomHost)));

        public void CreateRoom(string name)
        {
            if (!RoomMode || !_running) throw new InvalidOperationException("会话未启动");
            LeaveRoom();
            RoomId = Guid.NewGuid();
            RoomName = string.IsNullOrWhiteSpace(name) ? LocalName + "的房间" : name.Trim();
            if (RoomName.Length > 24) RoomName = RoomName.Substring(0, 24);
            IsRoomHost = true;
            RoomStatus = "房间已创建，等待玩家加入";
            _lastRoomPoll = 0;
        }

        public void JoinRoom(LanRoom room)
        {
            if (!RoomMode || !_running) throw new InvalidOperationException("会话未启动");
            if (room == null || room.Host == null || room.Id == Guid.Empty || room.Players >= room.Capacity) { RoomStatus = "房间已满"; return; }
            LeaveRoom();
            RoomId = room.Id;
            RoomName = room.Name;
            _roomHost = room.Host;
            _roomAllowed.Add(_roomHost.ToString());
            _roomSeen = Clock.NowMs;
            RoomStatus = "正在加入房间…";
            ConnectRoomPeer(_roomHost);
        }

        public void LeaveRoom()
        {
            if (RoomId != Guid.Empty)
            {
                byte[] bye = new byte[Protocol.HeaderSize];
                Protocol.WriteHeader(bye, MessageType.Bye, _localId, Seq());
                foreach (RemotePeer peer in _peerView) SendTo(bye, peer.Endpoint);
            }
            foreach (var peer in _peerView.ToArray()) RemovePeer(peer.Id, "退出房间");
            _hasRosterSequence = false;
            _rooms.RemoveAll(r => r.Id == RoomId);
            _peers.Clear();
            RebuildPeerView();
            _roomAllowed.Clear();
            _manualTargets.Clear();
            _manualAcked.Clear();
            _hasPose = false;
            Generation++;
            RoomId = Guid.Empty;
            RoomName = "";
            IsRoomHost = false;
            _roomHost = null;
            RoomStatus = "请选择创建或加入房间";
        }

        public void SearchRooms(string address = null)
        {
            if (!RoomMode || !_running) return;
            byte[] query = { 71, 76, 68, 2, 0 };
            if (!string.IsNullOrWhiteSpace(address))
            {
                string[] parts = address.Trim().Split(':');
                IPAddress ip; int port = _cfg.port;
                if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
                    (parts.Length == 2 && (!int.TryParse(parts[1], out port) || port < 1024 || port > 65535)))
                { RoomStatus = "请输入有效 IPv4 地址，可附加 :端口"; return; }
                IPEndPoint target = new IPEndPoint(ip, port);
                if (RoomId == Guid.Empty)
                {
                    _searchTarget = target;
                    RoomStatus = "正在搜索 " + target + " 上的房间…";
                }
                RawRoomSend(query, target);
            }
            else
            {
                foreach (IPEndPoint ep in BuildBroadcastEndpoints()) RawRoomSend(query, ep);
                if (_searchTarget != null) RawRoomSend(query, _searchTarget);
            }
        }

        private void PollRooms()
        {
            if (!RoomMode) return;
            double now = Clock.NowMs;
            _rooms.RemoveAll(r => now - r.Seen > 6500);
            if (!IsRoomHost && RoomId != Guid.Empty && now - _roomSeen > 6500)
            { LeaveRoom(); RoomStatus = "房主失去连接或加入失败，请重新选择房间"; }
            if (now - _lastRoomPoll < 1500) return;
            _lastRoomPoll = now;
            if (IsRoomHost)
            {
                byte[] ad = RoomAdvertisement();
                foreach (IPEndPoint ep in BuildBroadcastEndpoints()) RawRoomSend(ad, ep);
                foreach (RemotePeer peer in _peerView) RawRoomSend(ad, peer.Endpoint);
            }
            else if (RoomId == Guid.Empty) SearchRooms();
            else { SearchRooms(_roomHost.ToString()); ConnectRoomPeer(_roomHost); }
        }

        private byte[] RoomAdvertisement()
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Encoding.UTF8))
            {
                writer.Write(new byte[] {71,76,68,2,1});
                writer.Write(RoomId.ToByteArray());
                writer.Write(++_rosterSequence);
                writer.Write(RoomName);
                writer.Write((byte)(_peerView.Count + 1));
                writer.Write((byte)(_cfg.maxPeers + 1));
                writer.Write((byte)_peerView.Count);
                foreach (RemotePeer peer in _peerView)
                { writer.Write(peer.Endpoint.Address.GetAddressBytes()); writer.Write((ushort)peer.Endpoint.Port); }
                return stream.ToArray();
            }
        }

        private void ConnectRoomPeer(IPEndPoint ep)
        {
            SendTo(Protocol.BuildIdentity(MessageType.Hello, _localId, Seq(), _cfg.playerName,
                (ushort)_cfg.port, Protocol.FeaturesAll), ep);
        }

        private bool UnwrapRoom(ref RxPacket pkt)
        {
            byte[] data = pkt.Data;
            if (pkt.Length < 5 || data[0] != 71 || data[1] != 76 || data[3] != 2) return false;
            if (data[2] == 68)
            {
                if (data[4] == 0 && pkt.Length == 5 && IsRoomHost) RawRoomSend(RoomAdvertisement(), pkt.From);
                else if (data[4] == 1) ReadRoomAdvertisement(pkt);
                else if (data[4] == 2 && pkt.Length == 21 && _roomHost != null && pkt.From.Equals(_roomHost))
                {
                    byte[] rejected = new byte[16]; Array.Copy(data, 5, rejected, 0, 16);
                    if (new Guid(rejected) == RoomId && !IsRoomConnected) { LeaveRoom(); RoomStatus = "房间已满，加入被拒绝"; }
                }
                return false;
            }
            if (data[2] != 82 || pkt.Length < 20 + Protocol.HeaderSize || RoomId == Guid.Empty) return false;
            byte[] id = new byte[16]; Array.Copy(data, 4, id, 0, 16);
            if (new Guid(id) != RoomId) return false;
            if (!IsRoomHost && !_roomAllowed.Contains(pkt.From.ToString())) return false;
            pkt.Length -= 20;
            pkt.Data = new byte[pkt.Length]; Array.Copy(data, 20, pkt.Data, 0, pkt.Length);
            return true;
        }

        private void ReadRoomAdvertisement(RxPacket pkt)
        {
            try
            {
                using (var reader = new BinaryReader(new MemoryStream(pkt.Data, 5, pkt.Length - 5), Encoding.UTF8))
                {
                    var id = new Guid(reader.ReadBytes(16));
                    uint rosterSequence = reader.ReadUInt32();
                    string name = reader.ReadString();
                    int players = reader.ReadByte(), capacity = reader.ReadByte(), count = reader.ReadByte();
                    if (id == Guid.Empty || name.Length > 24 || capacity < 2 || capacity > 33 || players < 1 || players > capacity || count != players - 1) return;
                    var endpoints = new List<IPEndPoint>();
                    for (int i = 0; i < count; i++)
                    {
                        var ip = new IPAddress(reader.ReadBytes(4)); int port = reader.ReadUInt16();
                        if (port < 1024) return;
                        endpoints.Add(new IPEndPoint(ip, port));
                    }
                    if (reader.BaseStream.Position != reader.BaseStream.Length) return;
                    if (IsRoomHost && id == RoomId) return;
                    LanRoom room = _rooms.Find(r => r.Id == id && r.Host.Equals(pkt.From));
                    if (room == null)
                    {
                        if (_rooms.Count >= 64) return;
                        room = new LanRoom { Id = id, Host = pkt.From }; _rooms.Add(room);
                    }
                    room.Name = name; room.Players = players; room.Capacity = capacity; room.Seen = Clock.NowMs;
                    if (id == RoomId && !IsRoomHost && pkt.From.Equals(_roomHost))
                    {
                        // Only an admitted member receives the roster. Never join third parties before host acknowledgement.
                        bool admitted = _peerView.Exists(p => p.Endpoint.Equals(_roomHost));
                        if (admitted)
                        {
                            if (_hasRosterSequence && unchecked((int)(rosterSequence - _lastRosterSequence)) <= 0) return;
                            _hasRosterSequence = true; _lastRosterSequence = rosterSequence;
                            _roomAllowed.Clear(); _roomAllowed.Add(_roomHost.ToString());
                            _roomSeen = Clock.NowMs;
                            RoomStatus = "已加入房间";
                            foreach (IPEndPoint ep in endpoints) _roomAllowed.Add(ep.ToString());
                            foreach (var peer in _peerView.ToArray())
                                if (!_roomAllowed.Contains(peer.Endpoint.ToString())) RemovePeer(peer.Id, "已离开房间成员名单");
                            foreach (IPEndPoint ep in endpoints)
                                if (!(ep.Port == _cfg.port && _localAddresses.Contains(ep.Address))) ConnectRoomPeer(ep);
                        }
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is FormatException) { }
        }

        private void SendRoomRejection(IPEndPoint endpoint)
        {
            byte[] data = new byte[21];
            data[0]=71; data[1]=76; data[2]=68; data[3]=2; data[4]=2;
            Array.Copy(RoomId.ToByteArray(), 0, data, 5, 16);
            RawRoomSend(data, endpoint);
        }

        public string GetLocalAddressSummary()
        {
            var radmin = new List<string>();
            var lan = new List<string>();
            for (int i = 0; i < _localAddresses.Count; i++)
            {
                IPAddress a = _localAddresses[i];
                if (IPAddress.IsLoopback(a)) continue;
                byte[] b = a.GetAddressBytes();
                if (b.Length != 4) continue;
                // 过滤 169.254.x.x 链路本地无效地址
                if (b[0] == 169 && b[1] == 254) continue;
                string s = a.ToString();
                if (b[0] == 26) radmin.Add(s);
                else lan.Add(s);
            }
            radmin.AddRange(lan);
            if (radmin.Count > 3) radmin.RemoveRange(3, radmin.Count - 3);
            return radmin.Count > 0 ? string.Join(" / ", radmin) : "127.0.0.1";
        }

        public void SetPlayerName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                _cfg.playerName = "@auto";
                ResolvePlayerName();
                return;
            }
            string trimmed = name.Trim();
            if (trimmed.Length > 24) trimmed = trimmed.Substring(0, 24);
            _cfg.playerName = trimmed;
            if (_running && _peerView.Count > 0)
            {
                byte[] hello = Protocol.BuildIdentity(MessageType.Hello, _localId, Seq(), _cfg.playerName, (ushort)_cfg.port, Protocol.FeaturesAll);
                foreach (RemotePeer peer in _peerView) SendTo(hello, peer.Endpoint);
            }
        }

        private void RawRoomSend(byte[] data, IPEndPoint endpoint)
        {
            try { _socket?.SendTo(data, endpoint); }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }
    }
}

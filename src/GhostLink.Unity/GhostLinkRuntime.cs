using System;
using System.IO;
using GhostLink;
using UnityEngine;

#if GHOSTLINK_IL2CPP
using Il2CppInterop.Runtime.Attributes;
#endif

namespace GhostLink.Client
{
    /// <summary>
    /// 插件运行时：加载配置 -> 建会话 -> 每帧采样本地姿态与 15 骨骼 -> 广播并绘制对端攀岩人物。
    /// 注意：孤山独影 IL2CPP 发行版裁剪了 UnityEngine.GUI.DoTextField / Toggle，
    /// 因此本面板仅使用 GUI.Box / GUI.Label / GUI.Button + Event.current 自研输入框，100% 避免裁剪崩溃。
    /// </summary>
    public sealed class GhostLinkRuntime : MonoBehaviour
    {
        public const string Version = "0.5.0";

        private static GhostLinkRuntime _instance;

        private const int FieldNone = 0;
        private const int FieldNickname = 1;
        private const int FieldRoomName = 2;
        private const int FieldRoomAddress = 3;
        private const int FieldBindingHint = 4;

        private ClientConfig _client;
        private NetworkSession _session;
        private LocalPlayerBinder _binder;
        private GhostViewManager _ghosts;
        private Action<string> _info;
        private Action<string> _warn;
        private float _nextBindAttempt;
        private bool _hotkeysBroken;
        private bool _roomPanel = true;
        private string _bindingStatus = "等待进入游戏场景";
        private string _actionNotice = "";
        private string _bindingHint = "";
        private string _nicknameInput = "";
        private string _configPath;
        private float _lastBindWarning;
        private float _lastRuntimeWarning;
        private float _lastGuiWarning;
        private string[] _bindingCandidates = new string[0];
        private int _candidatePage;
        private string _roomName = "孤山联机房间";
        private string _roomAddress = "";
        private int _roomPage;
        private int _peerPage;
        private int _focusedField;
        private CursorLockMode _savedCursorLock;
        private bool _savedCursorVisible;
        private bool _cursorCaptured;
        private SceneTag _lastLocalScene;
        private bool _hasLastLocalScene;

        private void LateUpdate()
        {
            if (_roomPanel)
            {
                if (!_cursorCaptured)
                {
                    _savedCursorLock = Cursor.lockState;
                    _savedCursorVisible = Cursor.visible;
                    _cursorCaptured = true;
                }
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            else RestoreCursor();
        }

        private void RestoreCursor()
        {
            if (!_cursorCaptured) return;
            Cursor.lockState = _savedCursorLock;
            Cursor.visible = _savedCursorVisible;
            _cursorCaptured = false;
        }

        private void OnGUI()
        {
            try
            {
                DrawGuiSafe();
            }
            catch (Exception e)
            {
                if (Time.unscaledTime - _lastGuiWarning > 5f)
                {
                    _warn("联机面板绘制异常：" + e);
                    _lastGuiWarning = Time.unscaledTime;
                }
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void DrawGuiSafe()
        {
            Event current = Event.current;
            if (current != null && current.type == EventType.KeyDown)
            {
                if (current.keyCode == KeyCode.F6)
                {
                    _roomPanel = !_roomPanel;
                    _focusedField = FieldNone;
                    current.Use();
                    return;
                }
                if (_roomPanel && _focusedField != FieldNone)
                {
                    HandleFocusedInput(current);
                }
            }

            if (!_roomPanel)
            {
                string mini = _session != null && _session.RoomId != Guid.Empty
                    ? "GhostLink (" + (_session.Peers.Count + 1) + "人) [F6]"
                    : "GhostLink 联机 [F6]";
                if (GUI.Button(new Rect(16, 16, 185, 32), mini)) _roomPanel = true;
                return;
            }

            // 候选对象选择侧窗
            if (_bindingCandidates.Length > 0)
            {
                GUI.Box(new Rect(508, 16, 520, 480), "选择本地玩家对象（通常无需手动选择）");
                int candidatePages = Math.Max(1, (_bindingCandidates.Length + 7) / 8);
                _candidatePage = Math.Min(_candidatePage, candidatePages - 1);
                for (int row = 0; row < 8; row++)
                {
                    int index = _candidatePage * 8 + row;
                    if (index >= _bindingCandidates.Length) break;
                    if (GUI.Button(new Rect(518, 52 + row * 42, 500, 36), _bindingCandidates[index]))
                    {
                        _bindingHint = _bindingCandidates[index];
                        ApplyBindingHint();
                        _bindingCandidates = new string[0];
                        break;
                    }
                }
                if (GUI.Button(new Rect(518, 418, 120, 30), "上一页")) _candidatePage = Math.Max(0, _candidatePage - 1);
                if (GUI.Button(new Rect(648, 418, 120, 30), "下一页")) _candidatePage = Math.Min(candidatePages - 1, _candidatePage + 1);
                if (GUI.Button(new Rect(898, 418, 120, 30), "关闭")) _bindingCandidates = new string[0];
            }

            GUI.Box(new Rect(16, 16, 480, 565), "GhostLink " + Version + " · 孤山独影 局域网联机 (F6 收起)");
            if (GUI.Button(new Rect(426, 40, 58, 26), "收起"))
            {
                _roomPanel = false;
                _focusedField = FieldNone;
            }

            if (_session == null)
            {
                GUI.Label(new Rect(30, 80, 440, 60), "联机启动失败，请检查 BepInEx 日志与 UDP 端口 " + (_client != null ? _client.net.port : 47770) + " 占用。");
                return;
            }

            // 顶部：昵称 + 本机 IP
            GUI.Label(new Rect(30, 44, 50, 24), "昵称：");
            DrawInputBox(FieldNickname, new Rect(80, 42, 165, 24), _nicknameInput, "点击输入昵称");
            if (GUI.Button(new Rect(252, 42, 72, 24), "保存"))
            {
                _focusedField = FieldNone;
                _session.SetPlayerName(_nicknameInput);
                _nicknameInput = _session.LocalName;
                SaveConfigSafe();
                _actionNotice = "昵称已更新为：" + _nicknameInput;
            }
            GUI.Label(new Rect(30, 72, 450, 22), "本机 IP：" + _session.GetLocalAddressSummary() + "  (UDP " + _client.net.port + ")");
            GUI.Label(new Rect(30, 94, 450, 22), "当前状态：" + _session.RoomStatus);

            if (_session.RoomId != Guid.Empty)
            {
                DrawInRoomPanel();
                return;
            }

            DrawLobbyPanel();
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void DrawInputBox(int fieldId, Rect rect, string value, string placeholder)
        {
            bool focused = _focusedField == fieldId;
            string cursor = focused && ((int)(Time.unscaledTime * 2f) % 2 == 0) ? "|" : "";
            string text;
            if (string.IsNullOrEmpty(value))
            {
                text = focused ? cursor : ("(" + placeholder + ")");
            }
            else
            {
                text = value + cursor;
            }
            if (focused) text = "> " + text;

            if (GUI.Button(rect, text))
            {
                _focusedField = focused ? FieldNone : fieldId;
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void HandleFocusedInput(Event current)
        {
            if (current.keyCode == KeyCode.Escape || current.keyCode == KeyCode.Return || current.keyCode == KeyCode.KeypadEnter)
            {
                _focusedField = FieldNone;
                current.Use();
                return;
            }

            string text = GetFieldValue(_focusedField);
            int maxLen = GetFieldMaxLen(_focusedField);

            if (current.keyCode == KeyCode.Backspace)
            {
                if (text.Length > 0)
                {
                    SetFieldValue(_focusedField, text.Substring(0, text.Length - 1));
                }
                current.Use();
                return;
            }

            if (current.control && current.keyCode == KeyCode.V)
            {
                string clip = TryGetClipboard();
                if (!string.IsNullOrEmpty(clip))
                {
                    clip = clip.Trim();
                    string combined = text + clip;
                    if (combined.Length > maxLen) combined = combined.Substring(0, maxLen);
                    SetFieldValue(_focusedField, combined);
                }
                current.Use();
                return;
            }

            char ch = current.character;
            if (ch >= 32 && ch != 127 && text.Length < maxLen)
            {
                SetFieldValue(_focusedField, text + ch);
                current.Use();
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private string GetFieldValue(int fieldId)
        {
            switch (fieldId)
            {
                case FieldNickname: return _nicknameInput ?? "";
                case FieldRoomName: return _roomName ?? "";
                case FieldRoomAddress: return _roomAddress ?? "";
                case FieldBindingHint: return _bindingHint ?? "";
                default: return "";
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void SetFieldValue(int fieldId, string value)
        {
            switch (fieldId)
            {
                case FieldNickname: _nicknameInput = value; break;
                case FieldRoomName: _roomName = value; break;
                case FieldRoomAddress: _roomAddress = value; break;
                case FieldBindingHint: _bindingHint = value; break;
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private static int GetFieldMaxLen(int fieldId)
        {
            switch (fieldId)
            {
                case FieldNickname: return 24;
                case FieldRoomName: return 24;
                case FieldRoomAddress: return 64;
                case FieldBindingHint: return 128;
                default: return 32;
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private static string TryGetClipboard()
        {
            try
            {
                return GUIUtility.systemCopyBuffer ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void DrawInRoomPanel()
        {
            GUI.Label(new Rect(30, 122, 300, 24), "房间：" + _session.RoomName + (_session.IsRoomHost ? "（房主）" : "（成员）"));
            if (GUI.Button(new Rect(340, 120, 140, 28), _session.IsRoomHost ? "关闭房间" : "退出房间"))
            {
                _focusedField = FieldNone;
                _session.LeaveRoom();
                _ghosts.ClearAll();
                _actionNotice = "";
                return;
            }

            GUI.Label(new Rect(30, 152, 450, 22), "当前位置：" + _binder.SceneDisplayName);
            GUI.Label(new Rect(30, 174, 450, 22), "本地角色：" + (_binder.HasTarget ? _binder.TargetDescription : _bindingStatus));

            // 使用 GUI.Button 代替 GUI.Toggle，避免 IL2CPP 裁剪异常
            string filterLabel = _client.ignoreSceneFilter ? "[已开] 跨场景强制显示" : "[已关] 跨场景强制显示";
            if (GUI.Button(new Rect(30, 198, 220, 26), filterLabel))
            {
                _client.ignoreSceneFilter = !_client.ignoreSceneFilter;
                SaveConfigSafe();
            }
            if (GUI.Button(new Rect(260, 198, 105, 26), "显隐队友"))
            {
                _ghosts.ToggleVisible();
            }
            if (GUI.Button(new Rect(372, 198, 108, 26), "刷新广播"))
            {
                _session.SearchRooms();
            }

            // 队友列表 + 传送按钮
            int peerCount = _session.Peers.Count;
            GUI.Label(new Rect(30, 232, 450, 22), "已连接队友（" + peerCount + " 人，含自己共 " + (peerCount + 1) + " 人）：");
            int peerPages = Math.Max(1, (peerCount + 3) / 4);
            _peerPage = Math.Min(_peerPage, peerPages - 1);
            double now = _session.NowMs;

            if (peerCount == 0)
            {
                GUI.Label(new Rect(30, 260, 450, 26), "等待队友加入… 让队友在面板下方输入你的本机 IP 搜索加入。");
            }

            for (int row = 0; row < 4; row++)
            {
                int idx = _peerPage * 4 + row;
                if (idx >= peerCount) break;
                RemotePeer peer = _session.Peers[idx];
                PeerPose pose = peer.SamplePose(now, _session.Config);
                int y = 258 + row * 36;

                string status;
                bool canTeleport = false;
                if (!pose.HasData || pose.Stale)
                {
                    status = "等待进入存档";
                }
                else
                {
                    bool sameScene = _client.ignoreSceneFilter || (_hasLastLocalScene && (!pose.HasScene || pose.Scene.SameScene(_lastLocalScene)));
                    string stateTag = GhostViewManager.FormatStateTag(pose.Flags);
                    if (sameScene)
                    {
                        canTeleport = _binder.HasTarget;
                        status = "同世界" + (stateTag.Length > 0 ? "·" + stateTag : "");
                    }
                    else
                    {
                        status = "其他场景";
                    }
                }

                string line = peer.Name + " | " + peer.RttMs.ToString("0") + "ms | " + status;
                GUI.Label(new Rect(30, y + 4, 340, 26), line);

                bool oldEnabled = GUI.enabled;
                GUI.enabled = canTeleport;
                if (GUI.Button(new Rect(378, y, 102, 28), "传送到TA"))
                {
                    string msg;
                    if (_binder.TryTeleportTo(pose.Pos, pose.Rot, out msg))
                    {
                        _actionNotice = msg + "（" + peer.Name + "）";
                        _info(_actionNotice);
                    }
                    else
                    {
                        _actionNotice = msg;
                        _warn(msg);
                    }
                }
                GUI.enabled = oldEnabled;
            }

            if (peerPages > 1)
            {
                if (GUI.Button(new Rect(30, 404, 90, 24), "上一页")) _peerPage = Math.Max(0, _peerPage - 1);
                if (GUI.Button(new Rect(128, 404, 90, 24), "下一页")) _peerPage = Math.Min(peerPages - 1, _peerPage + 1);
            }

            if (!string.IsNullOrEmpty(_actionNotice))
            {
                GUI.Label(new Rect(30, 434, 450, 24), "提示：" + _actionNotice);
            }

            // 高级：手动重新绑定/排查
            GUI.Label(new Rect(30, 466, 450, 22), "高级绑定（正常会自动绑定 Aava，留空恢复自动）：");
            DrawInputBox(FieldBindingHint, new Rect(30, 490, 248, 26), _bindingHint, "留空为自动绑定");
            if (GUI.Button(new Rect(286, 490, 92, 26), "应用绑定"))
            {
                _focusedField = FieldNone;
                ApplyBindingHint();
            }
            if (GUI.Button(new Rect(384, 490, 96, 26), "重新绑定"))
            {
                string reason;
                if (_binder.BindNearestToCamera(out reason))
                {
                    _bindingStatus = "已绑定：" + reason;
                    _actionNotice = "重绑成功：" + reason;
                }
                else
                {
                    _actionNotice = "重绑失败：" + reason;
                }
            }
            if (GUI.Button(new Rect(30, 526, 160, 26), "浏览候选对象"))
            {
                _bindingCandidates = _binder.DescribeCandidates();
                _candidatePage = 0;
                if (_bindingCandidates.Length == 0) _actionNotice = "未找到候选对象，请先进入存档";
            }
            if (GUI.Button(new Rect(200, 526, 150, 26), "输出联机诊断日志"))
            {
                DumpPeers();
                _actionNotice = "已输出联机状态到 BepInEx 日志";
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void DrawLobbyPanel()
        {
            GUI.Label(new Rect(30, 122, 450, 22), "创建新房间（房主）：");
            DrawInputBox(FieldRoomName, new Rect(30, 146, 300, 28), _roomName, "点击输入房间名");
            if (GUI.Button(new Rect(340, 146, 140, 28), "创建房间"))
            {
                _focusedField = FieldNone;
                _session.CreateRoom(_roomName);
            }

            GUI.Label(new Rect(30, 188, 450, 22), "局域网房间列表（自动广播搜索）：");
            int pages = Math.Max(1, (_session.Rooms.Count + 4) / 5);
            _roomPage = Math.Min(_roomPage, pages - 1);
            if (_session.Rooms.Count == 0)
            {
                GUI.Label(new Rect(30, 220, 450, 26), "暂未发现局域网房间，可点击刷新或在下方输入房主 IP。");
            }
            for (int row = 0; row < 5; row++)
            {
                int index = _roomPage * 5 + row;
                if (index >= _session.Rooms.Count) break;
                LanRoom room = _session.Rooms[index];
                int y = 216 + row * 36;
                GUI.Label(new Rect(30, y + 4, 345, 26), room.Name + "  (" + room.Players + "/" + room.Capacity + ")  " + room.Host.Address);
                bool enabled = GUI.enabled;
                GUI.enabled = room.Players < room.Capacity;
                if (GUI.Button(new Rect(385, y, 95, 28), "加入"))
                {
                    _focusedField = FieldNone;
                    _session.JoinRoom(room);
                }
                GUI.enabled = enabled;
            }

            if (GUI.Button(new Rect(30, 404, 100, 28), "刷新列表")) _session.SearchRooms();
            if (GUI.Button(new Rect(140, 404, 100, 28), "上一页")) _roomPage = Math.Max(0, _roomPage - 1);
            if (GUI.Button(new Rect(250, 404, 100, 28), "下一页")) _roomPage = Math.Min(pages - 1, _roomPage + 1);

            GUI.Label(new Rect(30, 444, 450, 22), "Radmin LAN 异地联机：点击输入框填房主 IP（或点粘贴）：");
            DrawInputBox(FieldRoomAddress, new Rect(30, 470, 232, 28), _roomAddress, "如 26.23.173.165");
            if (GUI.Button(new Rect(268, 470, 62, 28), "粘贴"))
            {
                string clip = TryGetClipboard().Trim();
                if (clip.Length > 64) clip = clip.Substring(0, 64);
                if (!string.IsNullOrEmpty(clip)) _roomAddress = clip;
                _focusedField = FieldNone;
            }
            if (GUI.Button(new Rect(336, 470, 144, 28), "搜索此 IP"))
            {
                _focusedField = FieldNone;
                _session.SearchRooms(_roomAddress);
            }

            GUI.Label(new Rect(30, 508, 450, 48), "提示：纯局域网 UDP 联机，无需 Steam。\n若 Radmin 搜索不到，请双方放行 Windows 防火墙 UDP " + _client.net.port + " 端口。");
        }

        public static GhostLinkRuntime Instance
        {
#if GHOSTLINK_IL2CPP
            [HideFromIl2Cpp]
#endif
            get { return _instance; }
        }

        public NetworkSession Session
        {
#if GHOSTLINK_IL2CPP
            [HideFromIl2Cpp]
#endif
            get { return _session; }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void ApplyBindingHint()
        {
            _binder.SetNameHint(_bindingHint);
            _nextBindAttempt = 0;
            SaveConfigSafe();
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void SaveConfigSafe()
        {
            try
            {
                if (!string.IsNullOrEmpty(_configPath))
                {
                    File.WriteAllText(_configPath, ConfigJson.Save(_client));
                }
            }
            catch (Exception e)
            {
                _warn("保存配置失败：" + e.Message);
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        public static GhostLinkRuntime Install(string configPath, Action<string> info, Action<string> warn)
        {
            if (_instance != null) return _instance;

            GameObject go = new GameObject("GhostLink");
            go.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(go);

            GhostLinkRuntime rt = go.AddComponent<GhostLinkRuntime>();
            rt.Boot(configPath, info, warn);
            return rt;
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void Boot(string configPath, Action<string> info, Action<string> warn)
        {
            _instance = this;
            _info = info ?? delegate (string s) { };
            _warn = warn ?? delegate (string s) { };

            _configPath = configPath;
            _client = LoadOrCreate(configPath);
            _bindingHint = _client.localPlayerNameHint ?? "";
            _client.net.Sanitize();

            _binder = new LocalPlayerBinder(_client);

            _ghosts = gameObject.AddComponent<GhostViewManager>();
            _ghosts.Setup(_client, _info, _warn);

            Application.runInBackground = true;
            _client.net.enableDiscovery = true;
            _session = new NetworkSession(_client.net, new UnityLogAdapter(_info, _warn));
            _session.RoomMode = true;
            _session.PeerJoined += HandlePeerJoined;
            _session.PeerLeft += HandlePeerLeft;

            try
            {
                _session.Start();
            }
            catch (Exception e)
            {
                _warn("会话启动失败，联机功能停用：" + e.Message + "（检查端口 " + _client.net.port + " 是否被占用）");
                _session = null;
                return;
            }

            _nicknameInput = _session.LocalName;

            if (_client.net.manualPeers != null && _client.net.manualPeers.Length > 0)
            {
                _roomAddress = _client.net.manualPeers[0];
                _session.SearchRooms(_roomAddress);
            }

            _info("GhostLink " + Version + " 已加载 | 端口 " + _client.net.port +
                  " | 本机 IP " + _session.GetLocalAddressSummary() +
                  " | 广播发现 " + (_client.net.enableDiscovery ? "开" : "关"));
        }

        private void Update()
        {
            if (_session == null) return;

            HandleHotkeys();
            _session.Poll();
            try
            {
                TryBind();

                SceneTag scene;
                bool hasScene = _binder.TryGetScene(out scene);
                _hasLastLocalScene = hasScene;
                if (hasScene)
                {
                    _lastLocalScene = scene;
                    _ghosts.SetLocalScene(scene);
                }
                else
                {
                    _ghosts.ClearLocalScene();
                }

                Vec3 pos;
                Quat rot;
                Vec3 vel;
                PlayerFlags flags;
                byte[] ext;
                if (_binder.TryGetPoseWithExt(out pos, out rot, out vel, out flags, out ext))
                {
                    _session.SetLocalPose(pos, rot, vel, flags, hasScene ? (SceneTag?)scene : null, ext);
                }
                else
                {
                    _session.ClearLocalPose();
                }

                _ghosts.Tick(_session);
            }
            catch (Exception e)
            {
                _session.ClearLocalPose();
                _bindingStatus = "游戏接入异常：" + e.Message;
                if (Time.unscaledTime - _lastRuntimeWarning > 5f)
                {
                    _warn(e.ToString());
                    _lastRuntimeWarning = Time.unscaledTime;
                }
            }
        }

        private void OnDestroy()
        {
            RestoreCursor();
            if (_session != null)
            {
                _session.PeerJoined -= HandlePeerJoined;
                _session.PeerLeft -= HandlePeerLeft;
                _session.Dispose();
                _session = null;
            }
            if (_binder != null)
            {
                _binder.Dispose();
            }
            if (_instance == this)
            {
                _instance = null;
            }
        }

        // ---------------------------------------------------------------- 绑定

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void TryBind()
        {
            if (_binder.HasTarget) return;

            if (Time.unscaledTime < _nextBindAttempt) return;
            _nextBindAttempt = Time.unscaledTime + 1.0f;

            string reason;
            if (_binder.TryAutoBind(out reason))
            {
                _bindingStatus = "已绑定：" + reason;
                _info("已绑定本地玩家：" + reason);
            }
            else
            {
                _bindingStatus = reason;
                if (Time.unscaledTime - _lastBindWarning > 15f)
                {
                    _warn(reason);
                    _lastBindWarning = Time.unscaledTime;
                }
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void HandleHotkeys()
        {
            if (_hotkeysBroken || _client == null || !_client.enableHotkeys) return;

            try
            {
                if (Input.GetKeyDown(KeyCode.F8))
                {
                    _ghosts.ToggleVisible();
                }
                if (Input.GetKeyDown(KeyCode.F9))
                {
                    string reason;
                    if (_binder.BindNearestToCamera(out reason))
                    {
                        _bindingStatus = "已绑定：" + reason;
                        _info("已重新绑定本地玩家：" + reason);
                    }
                    else
                    {
                        _warn("重新绑定失败：" + reason);
                    }
                }
                if (Input.GetKeyDown(KeyCode.F7))
                {
                    DumpPeers();
                }
            }
            catch (Exception e)
            {
                _hotkeysBroken = true;
                _warn("旧输入热键不可用（不影响 F6 面板）：" + e.GetType().Name);
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void DumpPeers()
        {
            if (_session == null) return;
            double now = _session.NowMs;
            _info("本端 " + _session.LocalName + "#" + _session.LocalId.ToString("x8") +
                  " 场景=" + _binder.SceneDisplayName + " (" + _binder.CanonicalSceneKey + ")" +
                  " 角色=" + _binder.TargetDescription +
                  " 速率=" + _session.CurrentTickRate + "Hz 对端=" + _session.Peers.Count);
            for (int i = 0; i < _session.Peers.Count; i++)
            {
                RemotePeer p = _session.Peers[i];
                PeerPose pose = p.SamplePose(now, _session.Config);
                SkeletonPose skel;
                bool hasSkel = pose.Ext != null && Tlv.TryReadSkeleton(pose.Ext, out skel);
                _info("  " + p.Name + " @" + p.Endpoint +
                      " rtt=" + p.RttMs.ToString("0") + "ms" +
                      " 位置=" + pose.Pos +
                      " 状态=" + pose.Flags +
                      (hasSkel ? " [15骨骼]" : " [胶囊]") +
                      (pose.HasScene ? " " + pose.Scene : "") +
                      (pose.Stale ? " [延迟]" : ""));
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void HandlePeerJoined(RemotePeer peer)
        {
            _info("对端加入：" + peer.Name + " @" + peer.Endpoint);
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void HandlePeerLeft(RemotePeer peer)
        {
            _info("对端离开：" + peer.Name);
            _ghosts.OnPeerLeft(peer);
        }

        // ---------------------------------------------------------------- 配置

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private ClientConfig LoadOrCreate(string configPath)
        {
            try
            {
                if (!string.IsNullOrEmpty(configPath) && File.Exists(configPath))
                {
                    string json = File.ReadAllText(configPath);
                    ClientConfig cfg = new ClientConfig();
                    if (ConfigJson.TryLoad(json, cfg))
                    {
                        _info("已读取配置：" + configPath);
                        return cfg;
                    }
                    _warn("配置文件解析失败，改用默认值：" + configPath);
                }

                ClientConfig def = new ClientConfig();
                def.Sanitize();
                if (!string.IsNullOrEmpty(configPath))
                {
                    string dir = Path.GetDirectoryName(configPath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    File.WriteAllText(configPath, ConfigJson.Save(def));
                    _info("已生成默认配置：" + configPath);
                }
                return def;
            }
            catch (Exception e)
            {
                _warn("配置读写失败，使用默认值：" + e.Message);
                return new ClientConfig();
            }
        }
    }

    internal sealed class UnityLogAdapter : ILog
    {
        private readonly Action<string> _info;
        private readonly Action<string> _warn;

        public UnityLogAdapter(Action<string> info, Action<string> warn)
        {
            _info = info;
            _warn = warn;
        }

        public void Info(string message) { _info(message); }
        public void Warn(string message) { _warn(message); }
        public void Debug(string message) { }
    }
}

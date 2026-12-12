using System;
using System.Linq;
using System.Threading;
using GhostLink;

namespace GhostLink.Sim
{
    internal static class RoomTests
    {
        public static int Run()
        {
            var sessions = new NetworkSession[5];
            try
            {
                for (int i = 0; i < sessions.Length; i++)
                {
                    sessions[i] = new NetworkSession(new NetConfig { port = 49110 + i, maxPeers = 2, enableDiscovery = false }, NullLog.Instance) { RoomMode = true };
                    sessions[i].Start();
                }
                Action<int> pump = ms => {
                    double end = Clock.NowMs + ms;
                    while (Clock.NowMs < end) { foreach (var s in sessions) s.Poll(); Thread.Sleep(5); }
                };
                var host = sessions[0]; var a = sessions[1]; var b = sessions[2]; var other = sessions[3]; var full = sessions[4];
                host.CreateRoom("测试房间"); other.CreateRoom("另一个房间");
                foreach (var s in new[] { a, b, full }) s.SearchRooms("127.0.0.1:49110");
                pump(250);
                Check(a.Rooms.Count == 1 && a.Peers.Count == 0, "搜索房间不会自动连接");
                a.JoinRoom(a.Rooms[0]); pump(1800);
                b.JoinRoom(b.Rooms[0]); pump(3300);
                Check(host.Peers.Count == 2 && a.Peers.Count == 2 && b.Peers.Count == 2, "三人通过房主名单组成全互联");
                Check(other.Peers.Count == 0, "不同房间隔离");
                host.SetLocalPose(new Vec3(10, 20, 30), Quat.Identity, Vec3.Zero, PlayerFlags.None);
                pump(500);
                Check(a.Peers.Any(p => p.Id == host.LocalId && p.SamplePose(a.NowMs, a.Config).HasData && Math.Abs(p.SamplePose(a.NowMs, a.Config).Pos.X - 10) < 0.01), "房间内收到正确位置而非仅握手包");
                // Deliberately use stale vacancy information to exercise host-side capacity enforcement.
                full.JoinRoom(new LanRoom { Id = host.RoomId, Name = "stale", Host = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 49110), Players = 1, Capacity = 3 });
                pump(400);
                Check(full.RoomId == Guid.Empty && host.Peers.Count == 2, "满房立即拒绝");
                a.LeaveRoom(); pump(250);
                Check(a.Peers.Count == 0 && host.Peers.Count == 1, "成员退出清理连接");
                a.SearchRooms("127.0.0.1:49110"); pump(250);
                a.JoinRoom(a.Rooms[0]); pump(2000);
                Check(a.IsRoomConnected && host.Peers.Count == 2, "离开后重新加入");
                host.LeaveRoom(); pump(7000);
                Check(b.RoomId == Guid.Empty && b.Peers.Count == 0, "关闭房间后成员自动返回列表");
                Check(a.Rooms.Count == 0, "过期房间移除");
                Console.WriteLine("房间测试全部通过"); return 0;
            }
            catch (Exception e) { Console.WriteLine("FAIL: " + e); return 1; }
            finally { foreach (var s in sessions) s?.Dispose(); }
        }
        private static void Check(bool condition, string label)
        { if (!condition) throw new Exception(label); Console.WriteLine("PASS: " + label); }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using GhostLink;

namespace GhostLink.Sim
{
    /// <summary>
    /// 验证与自检工具。
    ///   run      : 单机多端全互联，量化插值误差（不需要虚拟局域网）
    ///   link     : 单端接入真实网络，用于验证蓝盾 / Radmin LAN 的连通性
    ///   selftest : 协议契约自检（版本拒绝、握手建表、场景切换清空缓冲）
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            try
            {
                Console.OutputEncoding = Encoding.UTF8;
            }
            catch (Exception)
            {
                // 部分终端不支持，忽略
            }

            string mode = args.Length > 0 ? args[0] : "run";
            switch (mode)
            {
                case "run":
                    return RunSim(args);
                case "link":
                    return RunLink(args);
                case "networktest":
                    return NetworkTests.Run();
                case "roomtest":
                    return RoomTests.Run();
                case "selftest":
                    return RunSelfTest(args);
                default:
                    Console.WriteLine("用法：");
                    Console.WriteLine("  GhostLink.Sim run      [--peers 3] [--seconds 8] [--basePort 47800] [--tick 20] [--interp 100]");
                    Console.WriteLine("  GhostLink.Sim link     [--port 47770] [--name 我] [--peers 26.1.2.3,26.1.2.4] [--seconds 0]");
                    Console.WriteLine("  GhostLink.Sim selftest [--port 47990]");
                    return 2;
            }
        }

        // ============================================================== run 模式

        private static int RunSim(string[] args)
        {
            int n = ParseInt(Arg(args, "--peers", "3"), 3);
            double seconds = ParseDouble(Arg(args, "--seconds", "8"), 8.0);
            int basePort = ParseInt(Arg(args, "--basePort", "47800"), 47800);
            int tickRate = ParseInt(Arg(args, "--tick", "20"), 20);
            double interp = ParseDouble(Arg(args, "--interp", "100"), 100.0);
            bool adaptive = Arg(args, "--adaptive", "false") == "true";

            if (n < 2 || n > 8)
            {
                Console.WriteLine("--peers 需在 2..8 之间");
                return 2;
            }

            NetworkSession[] sessions = new NetworkSession[n];
            for (int i = 0; i < n; i++)
            {
                NetConfig cfg = new NetConfig();
                cfg.playerName = "P" + i;
                cfg.port = basePort + i;
                cfg.tickRate = tickRate;
                cfg.adaptiveTick = adaptive;
                cfg.minTickRate = 10;
                cfg.maxTickRate = 30;
                cfg.interpDelayMs = (float)interp;
                cfg.enableDiscovery = false;
                cfg.maxPeers = n;
                cfg.verbose = false;

                List<string> targets = new List<string>();
                for (int j = 0; j < n; j++)
                {
                    if (j != i)
                    {
                        targets.Add("127.0.0.1:" + (basePort + j));
                    }
                }
                cfg.manualPeers = targets.ToArray();
                cfg.Sanitize();
                sessions[i] = new NetworkSession(cfg, new ConsoleLog(false));
            }

            Console.WriteLine("== 单机 " + n + " 端全互联验证：tick=" + tickRate + "Hz（自适应" + (adaptive ? "开" : "关")
                + "），插值=" + interp + "ms，时长=" + seconds + "s，协议 v" + Protocol.Version + " ==");

            for (int i = 0; i < n; i++)
            {
                sessions[i].Start();
            }

            Stopwatch sw = Stopwatch.StartNew();
            double nextReport = 1.0;
            List<double> errors = new List<double>();
            long maxGap = 0;

            while (sw.Elapsed.TotalSeconds < seconds)
            {
                double now = Clock.NowMs;
                for (int i = 0; i < n; i++)
                {
                    Vec3 pos;
                    Vec3 vel;
                    Quat rot;
                    Truth(i, now, out pos, out vel, out rot);
                    sessions[i].SetLocalPose(pos, rot, vel, PlayerFlags.Climbing, LocalScene(i, now));
                    sessions[i].Poll();
                }

                Thread.Sleep(16);

                if (sw.Elapsed.TotalSeconds >= nextReport)
                {
                    nextReport += 1.0;
                    long gap = Report(sessions, n, Clock.NowMs, interp, errors, sw.Elapsed.TotalSeconds);
                    if (gap > maxGap)
                    {
                        maxGap = gap;
                    }
                }
            }

            Console.WriteLine();
            Console.WriteLine("== 汇总 ==");

            int missing = 0;
            for (int i = 0; i < n; i++)
            {
                if (sessions[i].Peers.Count != n - 1)
                {
                    missing += (n - 1) - sessions[i].Peers.Count;
                }
            }

            double mean = 0.0;
            double max = 0.0;
            for (int i = 0; i < errors.Count; i++)
            {
                mean += errors[i];
                if (errors[i] > max)
                {
                    max = errors[i];
                }
            }
            if (errors.Count > 0)
            {
                mean /= errors.Count;
            }

            int payloadBytes = Protocol.HeaderSize + Protocol.StateFixedPayload + 6; // 含场景标签 TLV
            int effectiveTick = sessions[0].CurrentTickRate;
            long bytesPerSecPerPeer = (long)payloadBytes * effectiveTick;

            Console.WriteLine("样本数：" + errors.Count);
            Console.WriteLine("平均位置误差：" + mean.ToString("0.0000") + " m");
            Console.WriteLine("最大位置误差：" + max.ToString("0.0000") + " m");
            Console.WriteLine("缺失对端连接数：" + missing);
            Console.WriteLine("单对端上行带宽：" + bytesPerSecPerPeer + " B/s（" + (bytesPerSecPerPeer / 1024.0).ToString("0.0")
                + " KB/s，按 " + effectiveTick + "Hz 计，含 22B 扩展）");
            Console.WriteLine("最大渲染帧间隔：" + maxGap + " ms");

            bool pass = missing == 0 && errors.Count > 0 && mean < 0.20 && max < 1.5;

            for (int i = 0; i < n; i++)
            {
                sessions[i].Stop();
                sessions[i].Dispose();
            }

            Console.WriteLine(pass ? "结果：PASS" : "结果：FAIL");
            return pass ? 0 : 1;
        }

        /// <summary>仿真用场景：每端固定同一场景，visit 恒定，用于验证标签不干扰插值。</summary>
        private static SceneTag? LocalScene(int index, double nowMs)
        {
            return new SceneTag((ushort)(0x100 + index), 1);
        }

        private static long Report(NetworkSession[] sessions, int n, double now, double interp, List<double> errors, double elapsedSec)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("[t=").Append(elapsedSec.ToString("0.0")).Append("s] ");

            long maxGap = 0;
            for (int i = 0; i < n; i++)
            {
                sb.Append("P").Append(i).Append("(").Append(sessions[i].CurrentTickRate).Append("Hz)->");
                if (sessions[i].Peers.Count == 0)
                {
                    sb.Append("(none) ");
                    continue;
                }
                for (int k = 0; k < sessions[i].Peers.Count; k++)
                {
                    RemotePeer p = sessions[i].Peers[k];
                    PeerPose pose = p.SamplePose(now, sessions[i].Config);
                    int idx = NameIndex(p.Name);
                    Vec3 truthPos;
                    Vec3 truthVel;
                    Quat truthRot;
                    Truth(idx, now - interp, out truthPos, out truthVel, out truthRot);

                    double err = Vec3.Distance(pose.Pos, truthPos);
                    errors.Add(err);
                    sb.Append(p.Name).Append("(rtt ").Append(p.RttMs.ToString("0")).Append("ms, err ")
                      .Append(err.ToString("0.0000")).Append("m)");
                    if (k < sessions[i].Peers.Count - 1)
                    {
                        sb.Append(" ");
                    }

                    long age = (long)p.AgeMs(now);
                    if (age > maxGap)
                    {
                        maxGap = age;
                    }
                }
                sb.Append("  ");
            }

            Console.WriteLine(sb.ToString());
            return maxGap;
        }

        // ============================================================== selftest 模式

        private static int RunSelfTest(string[] args)
        {
            int port = ParseInt(Arg(args, "--port", "47990"), 47990);
            const uint RawId = 0x5678u;

            NetConfig cfg = new NetConfig();
            cfg.playerName = "SelfTest";
            cfg.port = port;
            cfg.enableDiscovery = false;
            cfg.adaptiveTick = false;
            cfg.maxPeers = 4;

            NetworkSession session = new NetworkSession(cfg, new ConsoleLog(true));
            session.Start();

            using (Socket raw = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                IPEndPoint target = new IPEndPoint(IPAddress.Loopback, port);
                int pass = 0;
                int total = 3;

                // 1) 版本不匹配的状态包必须被拒绝，且不建立对端
                byte[] bogus = new byte[Protocol.HeaderSize + Protocol.StateFixedPayload];
                Protocol.WriteHeader(bogus, MessageType.State, 0x1234u, 1);
                bogus[4] = 9; // 伪造 v9
                raw.SendTo(bogus, target);
                Pause(session, 150);

                bool ok1 = session.Peers.Count == 0;
                Console.WriteLine((ok1 ? "[PASS] " : "[FAIL] ") + "版本不匹配被拒绝，未建立对端（对端数 " + session.Peers.Count + "）");
                if (ok1)
                {
                    pass++;
                }

                // 2) 合法握手下应建立对端
                byte[] hello = Protocol.BuildIdentity(MessageType.Hello, RawId, 2, "Raw", (ushort)(port + 1), Protocol.FeaturesAll);
                raw.SendTo(hello, target);
                Pause(session, 150);

                bool ok2 = session.Peers.Count == 1 && session.Peers[0].ProtocolVersion == Protocol.Version;
                Console.WriteLine((ok2 ? "[PASS] " : "[FAIL] ") + "合法握手建立对端（协议 v"
                    + (session.Peers.Count == 1 ? session.Peers[0].ProtocolVersion.ToString() : "?") + "）");
                if (ok2)
                {
                    pass++;
                }

                // 3) 场景 visit 变化应清空该对端的快照缓冲
                ushort stateSeq = 1;
                raw.SendTo(MakeState(RawId, 3, stateSeq++, new SceneTag(0xAA, 1), new Vec3(1f, 2f, 3f)), target);
                Pause(session, 120);
                raw.SendTo(MakeState(RawId, 4, stateSeq++, new SceneTag(0xAA, 1), new Vec3(1.1f, 2f, 3f)), target);
                Pause(session, 120);
                int beforeSwitch = session.Peers.Count == 1 ? session.Peers[0].BufferedSnapshots : -1;

                raw.SendTo(MakeState(RawId, 5, stateSeq++, new SceneTag(0xAA, 2), new Vec3(50f, 2f, 3f)), target);
                Pause(session, 120);
                int afterSwitch = session.Peers.Count == 1 ? session.Peers[0].BufferedSnapshots : -1;

                bool ok3 = beforeSwitch >= 2 && afterSwitch == 1;
                Console.WriteLine((ok3 ? "[PASS] " : "[FAIL] ") + "场景切换清空快照（切换前 " + beforeSwitch + " 条，切换后 " + afterSwitch + " 条）");
                if (ok3)
                {
                    pass++;
                }

                session.Stop();
                session.Dispose();

                Console.WriteLine();
                Console.WriteLine("自检结果：" + pass + "/" + total + (pass == total ? "  PASS" : "  FAIL"));
                return pass == total ? 0 : 1;
            }
        }

        private static byte[] MakeState(uint senderId, uint msgSeq, ushort stateSeq, SceneTag scene, Vec3 pos)
        {
            return Protocol.BuildState(senderId, msgSeq, stateSeq, pos, Quat.Identity, Vec3.Zero,
                PlayerFlags.None, Tlv.BuildSceneTag(scene));
        }

        private static void Pause(NetworkSession session, int ms)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                session.Poll();
                Thread.Sleep(10);
            }
        }

        // ============================================================== link 模式

        private static int RunLink(string[] args)
        {
            int port = ParseInt(Arg(args, "--port", "47770"), 47770);
            string name = Arg(args, "--name", Environment.MachineName);
            string peers = Arg(args, "--peers", "");
            double seconds = ParseDouble(Arg(args, "--seconds", "0"), 0.0);
            bool discovery = Arg(args, "--discovery", "true") != "false";

            NetConfig cfg = new NetConfig();
            cfg.playerName = name;
            cfg.port = port;
            cfg.enableDiscovery = discovery;
            cfg.verbose = Arg(args, "--verbose", "false") == "true";

            if (!string.IsNullOrEmpty(peers))
            {
                cfg.manualPeers = peers.Split(new char[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            }
            cfg.Sanitize();

            NetworkSession session = new NetworkSession(cfg, new ConsoleLog(cfg.verbose));
            session.PeerJoined += delegate (RemotePeer p)
            {
                Console.WriteLine(">> 发现对端：" + p.Name + " @" + p.Endpoint);
            };
            session.PeerLeft += delegate (RemotePeer p)
            {
                Console.WriteLine("<< 对端离开：" + p.Name);
            };

            session.Start();
            Console.WriteLine("本机监听端口 " + port + "，按 Ctrl+C 结束。用同样的 --port 在另一台机器运行本工具即可验证连通性。");

            Stopwatch sw = Stopwatch.StartNew();
            double nextReport = 2.0;

            while (true)
            {
                double now = Clock.NowMs;
                double a = now / 1000.0 * 0.6;
                Vec3 pos = new Vec3((float)(Math.Cos(a) * 5.0), 1.0f, (float)(Math.Sin(a) * 5.0));
                Vec3 vel = new Vec3((float)(-Math.Sin(a) * 3.0), 0f, (float)(Math.Cos(a) * 3.0));
                Quat rot = Quat.FromYawDeg((float)(a * 180.0 / Math.PI));

                session.SetLocalPose(pos, rot, vel, PlayerFlags.None, new SceneTag(StableHash.Fnv1a16("link"), 1));
                session.Poll();
                Thread.Sleep(16);

                if (sw.Elapsed.TotalSeconds >= nextReport)
                {
                    nextReport += 2.0;
                    string list = session.Peers.Count == 0 ? "（暂无）" : "";
                    for (int i = 0; i < session.Peers.Count; i++)
                    {
                        RemotePeer p = session.Peers[i];
                        PeerPose pose = p.SamplePose(Clock.NowMs, cfg);
                        list += p.Name + "[rtt " + p.RttMs.ToString("0") + "ms, 上行丢包 "
                            + (p.ReportedLoss * 100f).ToString("0.0") + "%, 包 " + p.PacketsReceived
                            + ", 位置 " + pose.Pos + "] ";
                    }
                    Console.WriteLine("[" + sw.Elapsed.TotalSeconds.ToString("0") + "s] 速率 " + session.CurrentTickRate
                        + "Hz，对端数 " + session.Peers.Count + "：" + list);
                }

                if (seconds > 0 && sw.Elapsed.TotalSeconds >= seconds)
                {
                    break;
                }
            }

            session.Stop();
            session.Dispose();
            return 0;
        }

        // ============================================================== 工具

        /// <summary>解析式真值轨迹：半径与角速度随索引变化，便于逐端区分。</summary>
        private static void Truth(int index, double tMs, out Vec3 pos, out Vec3 vel, out Quat rot)
        {
            double w = 0.35 + 0.12 * index;
            double r = 8.0 + 2.0 * index;
            double a = w * (tMs / 1000.0);

            float x = (float)(Math.Cos(a) * r);
            float y = (float)(1.0 + 0.6 * Math.Sin(a * 1.7));
            float z = (float)(Math.Sin(a) * r);

            float vx = (float)(-Math.Sin(a) * r * w);
            float vy = (float)(0.6 * Math.Cos(a * 1.7) * 1.7 * w);
            float vz = (float)(Math.Cos(a) * r * w);

            pos = new Vec3(x, y, z);
            vel = new Vec3(vx, vy, vz);
            rot = Quat.FromYawDeg((float)(a * 180.0 / Math.PI));
        }

        private static int NameIndex(string name)
        {
            if (!string.IsNullOrEmpty(name) && name.Length >= 2 && name[0] == 'P')
            {
                int v;
                if (int.TryParse(name.Substring(1), out v))
                {
                    return v;
                }
            }
            return 0;
        }

        private static string Arg(string[] args, string key, string fallback)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == key)
                {
                    return args[i + 1];
                }
            }
            return fallback;
        }

        private static int ParseInt(string s, int fallback)
        {
            int v;
            return int.TryParse(s, out v) ? v : fallback;
        }

        private static double ParseDouble(string s, double fallback)
        {
            double v;
            return double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : fallback;
        }
    }
}

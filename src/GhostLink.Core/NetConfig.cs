using System;

namespace GhostLink
{
    /// <summary>
    /// 会话配置。刻意只用 public 字段 + 数组，以便 Unity 的 JsonUtility 直接序列化，
    /// 避免引入 System.Text.Json 等额外依赖。
    /// </summary>
    [Serializable]
    public class NetConfig
    {
        /// <summary>显示名（对其他端可见），最长 24 字节（UTF-8）。"@auto" 表示取计算机名。</summary>
        public string playerName = "@auto";

        /// <summary>本端 UDP 监听端口。所有端可使用同一端口号，只要不冲突即可。</summary>
        public int port = 47770;

        /// <summary>状态发送频率（Hz）。10-30 之间，20 为默认。adaptiveTick 开启时此为初值。</summary>
        public int tickRate = 20;

        /// <summary>自适应发送速率：依据对端回传的丢失率与 RTT 在 minTickRate..maxTickRate 之间调整。</summary>
        public bool adaptiveTick = true;

        public int minTickRate = 10;

        public int maxTickRate = 30;

        /// <summary>插值延迟（毫秒）。越大越平滑、越滞后；局域网建议 80-120。</summary>
        public float interpDelayMs = 100f;

        /// <summary>超过该时长未收到对端数据即标记为“信号丢失”，冻结在最后位置。</summary>
        public int staleMs = 1200;

        /// <summary>超过该时长未收到对端任何报文则踢出对端列表。</summary>
        public int peerTimeoutMs = 5000;

        /// <summary>当渲染时刻超过最新快照时的最大外推时长，超出后冻结。</summary>
        public int maxExtrapolateMs = 250;

        /// <summary>是否启用 UDP 广播自动发现。虚拟局域网转发广播不稳定时可关闭，改用 manualPeers。</summary>
        public bool enableDiscovery = true;

        /// <summary>广播信标间隔（毫秒）。</summary>
        public int discoveryIntervalMs = 2000;

        /// <summary>手动对端列表，元素格式 "192.168.1.10" 或 "26.12.34.56:47770"（省略端口则用本端端口）。</summary>
        public string[] manualPeers = new string[0];

        /// <summary>最多同时显示的对端数量，限制带宽与对象创建开销。</summary>
        public int maxPeers = 8;

        /// <summary>允许对端 IP:端口 变化（VPN 重连换 IP 时）。</summary>
        public bool allowEndpointMigration = true;

        /// <summary>输出详细日志。</summary>
        public bool verbose = false;

        public void Sanitize()
        {
            if (string.IsNullOrEmpty(playerName))
            {
                playerName = "Climber";
            }
            if (playerName.Length > 24)
            {
                playerName = playerName.Substring(0, 24);
            }
            if (port < 1024 || port > 65535)
            {
                port = 47770;
            }
            if (tickRate < 1)
            {
                tickRate = 20;
            }
            if (tickRate > 60)
            {
                tickRate = 60;
            }
            if (minTickRate < 1)
            {
                minTickRate = 10;
            }
            if (minTickRate > 60)
            {
                minTickRate = 60;
            }
            if (maxTickRate < 1)
            {
                maxTickRate = 30;
            }
            if (maxTickRate > 60)
            {
                maxTickRate = 60;
            }
            if (minTickRate > maxTickRate)
            {
                int swap = minTickRate;
                minTickRate = maxTickRate;
                maxTickRate = swap;
            }
            if (tickRate < minTickRate)
            {
                tickRate = minTickRate;
            }
            if (tickRate > maxTickRate)
            {
                tickRate = maxTickRate;
            }
            if (interpDelayMs < 0f)
            {
                interpDelayMs = 0f;
            }
            if (interpDelayMs > 500f)
            {
                interpDelayMs = 500f;
            }
            if (staleMs < 200)
            {
                staleMs = 200;
            }
            if (peerTimeoutMs < 1000)
            {
                peerTimeoutMs = 1000;
            }
            if (maxExtrapolateMs < 0)
            {
                maxExtrapolateMs = 0;
            }
            if (discoveryIntervalMs < 500)
            {
                discoveryIntervalMs = 500;
            }
            if (maxPeers < 1)
            {
                maxPeers = 1;
            }
            if (maxPeers > 32)
            {
                maxPeers = 32;
            }
            if (manualPeers == null)
            {
                manualPeers = new string[0];
            }
        }

        public NetConfig Clone()
        {
            NetConfig c = (NetConfig)MemberwiseClone();
            c.manualPeers = (string[])manualPeers.Clone();
            return c;
        }
    }
}

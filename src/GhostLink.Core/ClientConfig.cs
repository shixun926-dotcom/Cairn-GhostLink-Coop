using System;

namespace GhostLink
{
    /// <summary>
    /// 客户端侧配置：网络参数 + 渲染/绑定参数。
    /// 放在 Core 而非 Unity 层，是为了让配置的读写不依赖 UnityEngine.JsonUtility
    /// （IL2CPP 互操作下该 API 只接受 Il2CppSystem.Object，无法直接序列化托管 POCO）。
    /// </summary>
    public class ClientConfig
    {
        public NetConfig net = new NetConfig();

        /// <summary>Auto = 自动挑选；ByName = 按 localPlayerNameHint 匹配对象名。</summary>
        public string bindMode = "Auto";

        /// <summary>bindMode=ByName 时使用的名称片段（不区分大小写）。</summary>
        public string localPlayerNameHint = "";

        public bool showNameplates = true;

        public float ghostHeight = 1.8f;

        public float ghostRadius = 0.22f;

        /// <summary>F7 打印对端、F8 显隐、F9 重新绑定。</summary>
        public bool enableHotkeys = true;

        /// <summary>忽略场景隔离过滤（默认关；开启后即使处于不同子场景也强制显示对端）。</summary>
        public bool ignoreSceneFilter = false;

        public void Sanitize()
        {
            if (net == null)
            {
                net = new NetConfig();
            }
            net.Sanitize();
            if (string.IsNullOrEmpty(bindMode))
            {
                bindMode = "Auto";
            }
            if (localPlayerNameHint == null)
            {
                localPlayerNameHint = "";
            }
            if (ghostHeight < 0.2f)
            {
                ghostHeight = 1.8f;
            }
            if (ghostRadius < 0.05f)
            {
                ghostRadius = 0.22f;
            }
        }
    }

    /// <summary>
    /// 极简 JSON 读写，只覆盖配置文件的形态（对象 / 数组 / 字符串 / 数字 / 布尔）。
    /// 不引入任何第三方库，也不依赖引擎，Mono 与 IL2CPP 行为一致。
    /// </summary>
    public static class ConfigJson
    {
        public static string Save(ClientConfig c)
        {
            if (c == null)
            {
                c = new ClientConfig();
            }
            c.Sanitize();

            System.Text.StringBuilder sb = new System.Text.StringBuilder(1024);
            sb.Append("{\n");
            sb.Append("  \"net\": {\n");
            AppendString(sb, "playerName", c.net.playerName, 4).Append(",\n");
            AppendInt(sb, "port", c.net.port, 4).Append(",\n");
            AppendInt(sb, "tickRate", c.net.tickRate, 4).Append(",\n");
            AppendBool(sb, "adaptiveTick", c.net.adaptiveTick, 4).Append(",\n");
            AppendInt(sb, "minTickRate", c.net.minTickRate, 4).Append(",\n");
            AppendInt(sb, "maxTickRate", c.net.maxTickRate, 4).Append(",\n");
            AppendFloat(sb, "interpDelayMs", c.net.interpDelayMs, 4).Append(",\n");
            AppendInt(sb, "staleMs", c.net.staleMs, 4).Append(",\n");
            AppendInt(sb, "peerTimeoutMs", c.net.peerTimeoutMs, 4).Append(",\n");
            AppendInt(sb, "maxExtrapolateMs", c.net.maxExtrapolateMs, 4).Append(",\n");
            AppendBool(sb, "enableDiscovery", c.net.enableDiscovery, 4).Append(",\n");
            AppendInt(sb, "discoveryIntervalMs", c.net.discoveryIntervalMs, 4).Append(",\n");
            AppendStringArray(sb, "manualPeers", c.net.manualPeers, 4).Append(",\n");
            AppendInt(sb, "maxPeers", c.net.maxPeers, 4).Append(",\n");
            AppendBool(sb, "allowEndpointMigration", c.net.allowEndpointMigration, 4).Append(",\n");
            AppendBool(sb, "verbose", c.net.verbose, 4).Append("\n");
            sb.Append("  },\n");
            AppendString(sb, "bindMode", c.bindMode, 2).Append(",\n");
            AppendString(sb, "localPlayerNameHint", c.localPlayerNameHint, 2).Append(",\n");
            AppendBool(sb, "showNameplates", c.showNameplates, 2).Append(",\n");
            AppendFloat(sb, "ghostHeight", c.ghostHeight, 2).Append(",\n");
            AppendFloat(sb, "ghostRadius", c.ghostRadius, 2).Append(",\n");
            AppendBool(sb, "enableHotkeys", c.enableHotkeys, 2).Append(",\n");
            AppendBool(sb, "ignoreSceneFilter", c.ignoreSceneFilter, 2).Append("\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        /// <summary>把 JSON 合并进 target；缺失字段保留默认值，未知字段忽略。</summary>
        public static bool TryLoad(string json, ClientConfig target)
        {
            if (target == null || string.IsNullOrEmpty(json))
            {
                return false;
            }

            object root;
            int pos = 0;
            if (!TryParseValue(json, ref pos, out root))
            {
                return false;
            }

            System.Collections.Generic.Dictionary<string, object> top = root as System.Collections.Generic.Dictionary<string, object>;
            if (top == null)
            {
                return false;
            }

            object netObj;
            if (top.TryGetValue("net", out netObj))
            {
                System.Collections.Generic.Dictionary<string, object> net = netObj as System.Collections.Generic.Dictionary<string, object>;
                if (net != null)
                {
                    NetConfig n = target.net ?? new NetConfig();
                    n.playerName = GetString(net, "playerName", n.playerName);
                    n.port = GetInt(net, "port", n.port);
                    n.tickRate = GetInt(net, "tickRate", n.tickRate);
                    n.adaptiveTick = GetBool(net, "adaptiveTick", n.adaptiveTick);
                    n.minTickRate = GetInt(net, "minTickRate", n.minTickRate);
                    n.maxTickRate = GetInt(net, "maxTickRate", n.maxTickRate);
                    n.interpDelayMs = GetFloat(net, "interpDelayMs", n.interpDelayMs);
                    n.staleMs = GetInt(net, "staleMs", n.staleMs);
                    n.peerTimeoutMs = GetInt(net, "peerTimeoutMs", n.peerTimeoutMs);
                    n.maxExtrapolateMs = GetInt(net, "maxExtrapolateMs", n.maxExtrapolateMs);
                    n.enableDiscovery = GetBool(net, "enableDiscovery", n.enableDiscovery);
                    n.discoveryIntervalMs = GetInt(net, "discoveryIntervalMs", n.discoveryIntervalMs);
                    n.manualPeers = GetStringArray(net, "manualPeers", n.manualPeers);
                    n.maxPeers = GetInt(net, "maxPeers", n.maxPeers);
                    n.allowEndpointMigration = GetBool(net, "allowEndpointMigration", n.allowEndpointMigration);
                    n.verbose = GetBool(net, "verbose", n.verbose);
                    target.net = n;
                }
            }

            target.bindMode = GetString(top, "bindMode", target.bindMode);
            target.localPlayerNameHint = GetString(top, "localPlayerNameHint", target.localPlayerNameHint);
            target.showNameplates = GetBool(top, "showNameplates", target.showNameplates);
            target.ghostHeight = GetFloat(top, "ghostHeight", target.ghostHeight);
            target.ghostRadius = GetFloat(top, "ghostRadius", target.ghostRadius);
            target.enableHotkeys = GetBool(top, "enableHotkeys", target.enableHotkeys);
            target.ignoreSceneFilter = GetBool(top, "ignoreSceneFilter", target.ignoreSceneFilter);

            target.Sanitize();
            return true;
        }

        // ------------------------------------------------------------ 写入

        private static System.Text.StringBuilder Indent(System.Text.StringBuilder sb, int n)
        {
            for (int i = 0; i < n; i++)
            {
                sb.Append(' ');
            }
            return sb;
        }

        private static System.Text.StringBuilder AppendString(System.Text.StringBuilder sb, string key, string value, int indent)
        {
            Indent(sb, indent).Append('"').Append(key).Append("\": \"");
            sb.Append(Escape(value));
            return sb.Append('"');
        }

        private static System.Text.StringBuilder AppendInt(System.Text.StringBuilder sb, string key, int value, int indent)
        {
            Indent(sb, indent).Append('"').Append(key).Append("\": ");
            return sb.Append(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        private static System.Text.StringBuilder AppendBool(System.Text.StringBuilder sb, string key, bool value, int indent)
        {
            Indent(sb, indent).Append('"').Append(key).Append("\": ");
            return sb.Append(value ? "true" : "false");
        }

        private static System.Text.StringBuilder AppendFloat(System.Text.StringBuilder sb, string key, float value, int indent)
        {
            Indent(sb, indent).Append('"').Append(key).Append("\": ");
            return sb.Append(value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        }

        private static System.Text.StringBuilder AppendStringArray(System.Text.StringBuilder sb, string key, string[] values, int indent)
        {
            Indent(sb, indent).Append('"').Append(key).Append("\": [");
            if (values != null && values.Length > 0)
            {
                sb.Append('\n');
                for (int i = 0; i < values.Length; i++)
                {
                    Indent(sb, indent + 2).Append('"').Append(Escape(values[i])).Append('"');
                    if (i < values.Length - 1)
                    {
                        sb.Append(',');
                    }
                    sb.Append('\n');
                }
                Indent(sb, indent);
            }
            return sb.Append(']');
        }

        private static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }
            System.Text.StringBuilder sb = new System.Text.StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------ 读取

        private static string GetString(System.Collections.Generic.Dictionary<string, object> d, string key, string fallback)
        {
            object v;
            if (d.TryGetValue(key, out v) && v is string)
            {
                return (string)v;
            }
            return fallback;
        }

        private static int GetInt(System.Collections.Generic.Dictionary<string, object> d, string key, int fallback)
        {
            object v;
            if (d.TryGetValue(key, out v) && v is double)
            {
                return (int)Math.Round((double)v);
            }
            return fallback;
        }

        private static float GetFloat(System.Collections.Generic.Dictionary<string, object> d, string key, float fallback)
        {
            object v;
            if (d.TryGetValue(key, out v) && v is double)
            {
                return (float)(double)v;
            }
            return fallback;
        }

        private static bool GetBool(System.Collections.Generic.Dictionary<string, object> d, string key, bool fallback)
        {
            object v;
            if (d.TryGetValue(key, out v) && v is bool)
            {
                return (bool)v;
            }
            return fallback;
        }

        private static string[] GetStringArray(System.Collections.Generic.Dictionary<string, object> d, string key, string[] fallback)
        {
            object v;
            if (!d.TryGetValue(key, out v))
            {
                return fallback;
            }
            System.Collections.Generic.List<object> list = v as System.Collections.Generic.List<object>;
            if (list == null)
            {
                return fallback;
            }
            string[] result = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                result[i] = list[i] as string ?? string.Empty;
            }
            return result;
        }

        private static void SkipWhitespace(string s, ref int p)
        {
            while (p < s.Length && (s[p] == ' ' || s[p] == '\t' || s[p] == '\r' || s[p] == '\n'))
            {
                p++;
            }
        }

        private static bool TryParseValue(string s, ref int p, out object value)
        {
            value = null;
            SkipWhitespace(s, ref p);
            if (p >= s.Length)
            {
                return false;
            }

            char c = s[p];
            if (c == '{')
            {
                return TryParseObject(s, ref p, out value);
            }
            if (c == '[')
            {
                return TryParseArray(s, ref p, out value);
            }
            if (c == '"')
            {
                string str;
                if (!TryParseString(s, ref p, out str))
                {
                    return false;
                }
                value = str;
                return true;
            }
            if (c == 't' && Matches(s, p, "true"))
            {
                p += 4;
                value = true;
                return true;
            }
            if (c == 'f' && Matches(s, p, "false"))
            {
                p += 5;
                value = false;
                return true;
            }
            if (c == 'n' && Matches(s, p, "null"))
            {
                p += 4;
                value = null;
                return true;
            }
            return TryParseNumber(s, ref p, out value);
        }

        private static bool Matches(string s, int p, string token)
        {
            return p + token.Length <= s.Length && string.CompareOrdinal(s, p, token, 0, token.Length) == 0;
        }

        private static bool TryParseObject(string s, ref int p, out object value)
        {
            value = null;
            System.Collections.Generic.Dictionary<string, object> dict =
                new System.Collections.Generic.Dictionary<string, object>();

            p++; // {
            SkipWhitespace(s, ref p);
            if (p < s.Length && s[p] == '}')
            {
                p++;
                value = dict;
                return true;
            }

            while (p < s.Length)
            {
                SkipWhitespace(s, ref p);
                string key;
                if (!TryParseString(s, ref p, out key))
                {
                    return false;
                }
                SkipWhitespace(s, ref p);
                if (p >= s.Length || s[p] != ':')
                {
                    return false;
                }
                p++;
                object item;
                if (!TryParseValue(s, ref p, out item))
                {
                    return false;
                }
                dict[key] = item;

                SkipWhitespace(s, ref p);
                if (p >= s.Length)
                {
                    return false;
                }
                if (s[p] == ',')
                {
                    p++;
                    continue;
                }
                if (s[p] == '}')
                {
                    p++;
                    value = dict;
                    return true;
                }
                return false;
            }
            return false;
        }

        private static bool TryParseArray(string s, ref int p, out object value)
        {
            value = null;
            System.Collections.Generic.List<object> list = new System.Collections.Generic.List<object>();

            p++; // [
            SkipWhitespace(s, ref p);
            if (p < s.Length && s[p] == ']')
            {
                p++;
                value = list;
                return true;
            }

            while (p < s.Length)
            {
                object item;
                if (!TryParseValue(s, ref p, out item))
                {
                    return false;
                }
                list.Add(item);

                SkipWhitespace(s, ref p);
                if (p >= s.Length)
                {
                    return false;
                }
                if (s[p] == ',')
                {
                    p++;
                    continue;
                }
                if (s[p] == ']')
                {
                    p++;
                    value = list;
                    return true;
                }
                return false;
            }
            return false;
        }

        private static bool TryParseString(string s, ref int p, out string value)
        {
            value = null;
            SkipWhitespace(s, ref p);
            if (p >= s.Length || s[p] != '"')
            {
                return false;
            }
            p++;

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            while (p < s.Length)
            {
                char c = s[p++];
                if (c == '"')
                {
                    value = sb.ToString();
                    return true;
                }
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                if (p >= s.Length)
                {
                    return false;
                }
                char e = s[p++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (p + 4 > s.Length)
                        {
                            return false;
                        }
                        int code;
                        if (!int.TryParse(s.Substring(p, 4), System.Globalization.NumberStyles.HexNumber,
                                System.Globalization.CultureInfo.InvariantCulture, out code))
                        {
                            return false;
                        }
                        sb.Append((char)code);
                        p += 4;
                        break;
                    default:
                        return false;
                }
            }
            return false;
        }

        private static bool TryParseNumber(string s, ref int p, out object value)
        {
            value = null;
            int start = p;
            while (p < s.Length)
            {
                char c = s[p];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                {
                    p++;
                    continue;
                }
                break;
            }
            if (p == start)
            {
                return false;
            }
            double d;
            if (!double.TryParse(s.Substring(start, p - start),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out d))
            {
                return false;
            }
            value = d;
            return true;
        }
    }
}

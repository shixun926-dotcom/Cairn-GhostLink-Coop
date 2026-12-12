using System;
using System.Buffers.Binary;
using System.Text;

namespace GhostLink
{
    public enum MessageType : byte
    {
        Beacon = 0x01,
        Hello = 0x02,
        HelloAck = 0x03,
        Bye = 0x04,
        State = 0x10,
        Reliable = 0x20,
        ReliableAck = 0x21,
        Ping = 0x30,
        Pong = 0x31
    }

    public struct PacketHeader
    {
        public byte Version;
        public MessageType Type;
        public byte Flags;
        public uint SenderId;
        public uint Seq;
    }

    /// <summary>
    /// 线路格式（小端）。v2 相对 v1 的三处变化：
    /// 1) 身份报文尾部追加 protocolVersion，握手期可显式协商并给出拒绝原因；
    /// 2) 状态报文固定负载 35 → 37 字节，新增独立 stateSeq（不再借用报文头 seq），
    ///    使接收方能精确统计"对方状态包的丢失率"，并经 Pong 回传，形成速率闭环；
    /// 3) 场景标签走 TLV type 4，不占用固定布局。
    /// </summary>
    public static class Protocol
    {
        public const byte Version = 2;
        public const int HeaderSize = 16;
        public const int MaxDatagram = 512;
        public const int MaxNameBytes = 24;
        public const int MaxExtBytes = 128;
        public const int StateFixedPayload = 37;

        /// <summary>支持状态包尾部 TLV 扩展块。</summary>
        public const ushort FeatureTlv = 1 << 0;
        /// <summary>状态包携带场景标签（TLV type 4）。</summary>
        public const ushort FeatureSceneTag = 1 << 1;
        /// <summary>状态包携带独立 stateSeq，接收方可统计丢包。</summary>
        public const ushort FeatureStateSeq = 1 << 2;
        /// <summary>Pong 回传丢失率，形成发送速率闭环。</summary>
        public const ushort FeatureLossReport = 1 << 3;
        /// <summary>状态包携带 15 关节骨骼姿态（TLV type 5）。</summary>
        public const ushort FeatureSkeleton = 1 << 4;

        public const ushort FeaturesAll = FeatureTlv | FeatureSceneTag | FeatureStateSeq | FeatureLossReport | FeatureSkeleton;

        public const byte TlvSceneTag = 4;
        public const byte TlvSkeleton = 5;

        private const byte Magic0 = (byte)'G';
        private const byte Magic1 = (byte)'H';
        private const byte Magic2 = (byte)'L';
        private const byte Magic3 = (byte)'K';

        // ---------- 头 ----------

        public static int WriteHeader(byte[] buf, MessageType type, uint senderId, uint seq, byte flags = 0)
        {
            buf[0] = Magic0;
            buf[1] = Magic1;
            buf[2] = Magic2;
            buf[3] = Magic3;
            buf[4] = Version;
            buf[5] = (byte)type;
            buf[6] = flags;
            buf[7] = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8), senderId);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12), seq);
            return HeaderSize;
        }

        /// <summary>只校验魔数，不校验版本——版本不匹配要在上层给出明确原因，而不是静默丢弃。</summary>
        public static bool TryReadHeader(byte[] buf, int length, out PacketHeader header)
        {
            header = default(PacketHeader);
            if (buf == null || length < HeaderSize)
            {
                return false;
            }
            if (buf[0] != Magic0 || buf[1] != Magic1 || buf[2] != Magic2 || buf[3] != Magic3)
            {
                return false;
            }
            header.Version = buf[4];
            header.Type = (MessageType)buf[5];
            header.Flags = buf[6];
            header.SenderId = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(8));
            header.Seq = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(12));
            return true;
        }

        // ---------- 身份类报文（Beacon / Hello / HelloAck） ----------
        // 负载：u8 nameLen | name[nameLen] | u16 port | u16 features | u16 protocolVersion

        public static byte[] BuildIdentity(MessageType type, uint senderId, uint seq, string name, ushort port, ushort features)
        {
            byte[] nameBytes = Encoding.UTF8.GetBytes(name ?? string.Empty);
            int keep = Math.Min(nameBytes.Length, MaxNameBytes);
            byte[] buf = new byte[HeaderSize + 1 + keep + 6];
            int p = WriteHeader(buf, type, senderId, seq);
            buf[p++] = (byte)keep;
            Array.Copy(nameBytes, 0, buf, p, keep);
            p += keep;
            WriteU16(buf, ref p, port);
            WriteU16(buf, ref p, features);
            WriteU16(buf, ref p, Version);
            return buf;
        }

        public static bool TryParseIdentity(byte[] buf, int length, out string name, out ushort port, out ushort features, out ushort protocolVersion)
        {
            name = string.Empty;
            port = 0;
            features = 0;
            protocolVersion = 0;

            int p = HeaderSize;
            if (length <= p)
            {
                return false;
            }
            int nameLen = buf[p++];
            if (nameLen > MaxNameBytes || length < p + nameLen + 4)
            {
                return false;
            }
            name = Encoding.UTF8.GetString(buf, p, nameLen);
            p += nameLen;
            port = ReadU16(buf, ref p);
            features = ReadU16(buf, ref p);

            // v1 报文没有版本字段，容错为 0（视为旧端）
            if (length >= p + 2)
            {
                protocolVersion = ReadU16(buf, ref p);
            }
            return true;
        }

        // ---------- 状态报文 ----------
        // 负载：f32 xyz | i16 wxyz | f32 vel xyz | u16 flags | u16 stateSeq | u8 extLen | ext[extLen]

        public static byte[] BuildState(uint senderId, uint seq, ushort stateSeq, in Vec3 pos, in Quat rot, in Vec3 vel, PlayerFlags flags, byte[] ext)
        {
            int extLen = 0;
            if (ext != null && ext.Length > 0)
            {
                extLen = Math.Min(ext.Length, MaxExtBytes);
            }

            byte[] buf = new byte[HeaderSize + StateFixedPayload + extLen];
            int p = WriteHeader(buf, MessageType.State, senderId, seq);

            WriteF32(buf, ref p, pos.X);
            WriteF32(buf, ref p, pos.Y);
            WriteF32(buf, ref p, pos.Z);

            short qx, qy, qz, qw;
            rot.Pack(out qx, out qy, out qz, out qw);
            WriteI16(buf, ref p, qx);
            WriteI16(buf, ref p, qy);
            WriteI16(buf, ref p, qz);
            WriteI16(buf, ref p, qw);

            WriteF32(buf, ref p, vel.X);
            WriteF32(buf, ref p, vel.Y);
            WriteF32(buf, ref p, vel.Z);

            WriteU16(buf, ref p, (ushort)flags);
            WriteU16(buf, ref p, stateSeq);
            buf[p++] = (byte)extLen;

            if (extLen > 0)
            {
                Array.Copy(ext, 0, buf, p, extLen);
            }
            return buf;
        }

        public static bool TryParseState(byte[] buf, int length, out Vec3 pos, out Quat rot, out Vec3 vel,
            out PlayerFlags flags, out ushort stateSeq, out byte[] ext)
        {
            pos = Vec3.Zero;
            rot = Quat.Identity;
            vel = Vec3.Zero;
            flags = PlayerFlags.None;
            stateSeq = 0;
            ext = null;

            if (length < HeaderSize + StateFixedPayload)
            {
                return false;
            }

            int p = HeaderSize;
            float px = ReadF32(buf, ref p);
            float py = ReadF32(buf, ref p);
            float pz = ReadF32(buf, ref p);
            pos = new Vec3(px, py, pz);

            short qx = ReadI16(buf, ref p);
            short qy = ReadI16(buf, ref p);
            short qz = ReadI16(buf, ref p);
            short qw = ReadI16(buf, ref p);
            rot = Quat.Unpack(qx, qy, qz, qw);

            float vx = ReadF32(buf, ref p);
            float vy = ReadF32(buf, ref p);
            float vz = ReadF32(buf, ref p);
            vel = new Vec3(vx, vy, vz);

            flags = (PlayerFlags)ReadU16(buf, ref p);
            stateSeq = ReadU16(buf, ref p);
            int extLen = buf[p++];

            if (extLen > 0)
            {
                int available = length - p;
                if (extLen > available)
                {
                    extLen = available;
                }
                if (extLen > 0)
                {
                    ext = new byte[extLen];
                    Array.Copy(buf, p, ext, 0, extLen);
                }
            }
            return true;
        }

        // ---------- 令牌报文（Ping / Pong） ----------
        // Ping：u32 token
        // Pong：u32 token | u8 lossPermille（可选，旧端不带）

        public static byte[] BuildPing(uint senderId, uint seq, uint token)
        {
            byte[] buf = new byte[HeaderSize + 4];
            int p = WriteHeader(buf, MessageType.Ping, senderId, seq);
            WriteU32(buf, ref p, token);
            return buf;
        }

        public static byte[] BuildPong(uint senderId, uint seq, uint token, byte lossPermille)
        {
            byte[] buf = new byte[HeaderSize + 5];
            int p = WriteHeader(buf, MessageType.Pong, senderId, seq);
            WriteU32(buf, ref p, token);
            buf[p] = lossPermille;
            return buf;
        }

        public static bool TryParseToken(byte[] buf, int length, out uint token)
        {
            token = 0;
            if (length < HeaderSize + 4)
            {
                return false;
            }
            int p = HeaderSize;
            token = ReadU32(buf, ref p);
            return true;
        }

        public static bool TryParsePong(byte[] buf, int length, out uint token, out byte lossPermille)
        {
            token = 0;
            lossPermille = 0;
            if (length < HeaderSize + 4)
            {
                return false;
            }
            int p = HeaderSize;
            token = ReadU32(buf, ref p);
            if (length >= p + 1)
            {
                lossPermille = buf[p];
            }
            return true;
        }

        // ---------- 可靠控制报文（预留，当前仅文档约定） ----------

        public static byte[] BuildReliable(uint senderId, uint seq, ushort messageId, byte innerType, byte[] inner)
        {
            int innerLen = inner == null ? 0 : inner.Length;
            byte[] buf = new byte[HeaderSize + 5 + innerLen];
            int p = WriteHeader(buf, MessageType.Reliable, senderId, seq);
            WriteU16(buf, ref p, messageId);
            buf[p++] = innerType;
            WriteU16(buf, ref p, (ushort)innerLen);
            if (innerLen > 0)
            {
                Array.Copy(inner, 0, buf, p, innerLen);
            }
            return buf;
        }

        public static byte[] BuildReliableAck(uint senderId, uint seq, ushort messageId)
        {
            byte[] buf = new byte[HeaderSize + 2];
            int p = WriteHeader(buf, MessageType.ReliableAck, senderId, seq);
            WriteU16(buf, ref p, messageId);
            return buf;
        }

        // ---------- 基础读写 ----------

        internal static void WriteU16(byte[] b, ref int p, ushort v)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(p), v);
            p += 2;
        }

        internal static void WriteU32(byte[] b, ref int p, uint v)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(p), v);
            p += 4;
        }

        internal static void WriteI16(byte[] b, ref int p, short v)
        {
            BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(p), v);
            p += 2;
        }

        internal static void WriteF32(byte[] b, ref int p, float v)
        {
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(p), BitConverter.SingleToInt32Bits(v));
            p += 4;
        }

        internal static ushort ReadU16(byte[] b, ref int p)
        {
            ushort v = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(p));
            p += 2;
            return v;
        }

        internal static uint ReadU32(byte[] b, ref int p)
        {
            uint v = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(p));
            p += 4;
            return v;
        }

        internal static short ReadI16(byte[] b, ref int p)
        {
            short v = BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(p));
            p += 2;
            return v;
        }

        internal static float ReadF32(byte[] b, ref int p)
        {
            float v = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p)));
            p += 4;
            return v;
        }
    }

    /// <summary>
    /// 状态包尾部的 TLV 扩展块。
    /// 规则：未知 type 必须跳过，不得因未知扩展而丢包——这是后续加字段不破坏旧版本的唯一保证。
    /// </summary>
    public static class Tlv
    {
        public const int MaxBytes = Protocol.MaxExtBytes;

        /// <summary>构造单条 TLV 记录：u8 type | u8 len | value[len]。</summary>
        public static byte[] Single(byte type, byte[] value)
        {
            int len = value == null ? 0 : Math.Min(value.Length, 255);
            byte[] buf = new byte[2 + len];
            buf[0] = type;
            buf[1] = (byte)len;
            if (len > 0)
            {
                Array.Copy(value, 0, buf, 2, len);
            }
            return buf;
        }

        /// <summary>场景标签（type 4）：u16 sceneId | u16 visit。</summary>
        public static byte[] BuildSceneTag(SceneTag tag)
        {
            byte[] value = new byte[4];
            int p = 0;
            Protocol.WriteU16(value, ref p, tag.SceneId);
            Protocol.WriteU16(value, ref p, tag.Visit);
            return Single(Protocol.TlvSceneTag, value);
        }

        public static bool TryReadSceneTag(byte[] ext, out SceneTag tag)
        {
            tag = default(SceneTag);
            byte[] value;
            if (!TryFind(ext, Protocol.TlvSceneTag, out value) || value.Length < 4)
            {
                return false;
            }
            int p = 0;
            ushort id = Protocol.ReadU16(value, ref p);
            ushort visit = Protocol.ReadU16(value, ref p);
            tag = new SceneTag(id, visit);
            return true;
        }

        /// <summary>
        /// 骨骼姿态（type 5）：u8 characterId | u8 mode | 15 * (i16 dx, i16 dy, i16 dz)（毫米单位，范围 ±32.7m）。
        /// 负载 92 字节，加上 2 字节头共 94 字节，与 6 字节 SceneTag 合并为 100 字节 <= MaxExtBytes(128)。
        /// </summary>
        public static byte[] BuildSkeleton(SkeletonPose pose)
        {
            if (pose == null)
            {
                return null;
            }
            byte[] value = new byte[2 + SkeletonPose.JointCount * 6];
            int p = 0;
            value[p++] = pose.CharacterId;
            value[p++] = pose.Mode;
            for (int i = 0; i < SkeletonPose.JointCount; i++)
            {
                Vec3 j = pose.Joints[i];
                Protocol.WriteI16(value, ref p, ToMillimeters(j.X));
                Protocol.WriteI16(value, ref p, ToMillimeters(j.Y));
                Protocol.WriteI16(value, ref p, ToMillimeters(j.Z));
            }
            return Single(Protocol.TlvSkeleton, value);
        }

        public static bool TryReadSkeleton(byte[] ext, out SkeletonPose pose)
        {
            pose = null;
            byte[] value;
            int expected = 2 + SkeletonPose.JointCount * 6;
            if (!TryFind(ext, Protocol.TlvSkeleton, out value) || value.Length < expected)
            {
                return false;
            }
            SkeletonPose result = new SkeletonPose();
            int p = 0;
            result.CharacterId = value[p++];
            result.Mode = value[p++];
            for (int i = 0; i < SkeletonPose.JointCount; i++)
            {
                float x = Protocol.ReadI16(value, ref p) * 0.001f;
                float y = Protocol.ReadI16(value, ref p) * 0.001f;
                float z = Protocol.ReadI16(value, ref p) * 0.001f;
                result.Joints[i] = new Vec3(x, y, z);
            }
            pose = result;
            return true;
        }

        private static short ToMillimeters(float meters)
        {
            if (float.IsNaN(meters) || float.IsInfinity(meters))
            {
                return 0;
            }
            float mm = meters * 1000f;
            if (mm > 32767f) return 32767;
            if (mm < -32767f) return -32767;
            return (short)Math.Round(mm);
        }

        public static bool TryFind(byte[] ext, byte type, out byte[] value)
        {
            value = null;
            if (ext == null)
            {
                return false;
            }
            int p = 0;
            while (p + 2 <= ext.Length)
            {
                byte t = ext[p];
                int len = ext[p + 1];
                int start = p + 2;
                if (start + len > ext.Length)
                {
                    return false;
                }
                if (t == type)
                {
                    value = new byte[len];
                    Array.Copy(ext, start, value, 0, len);
                    return true;
                }
                p = start + len;
            }
            return false;
        }

        /// <summary>把两段扩展块拼接（前置场景标签，后接调用方自定义 TLV）。</summary>
        public static byte[] Concat(byte[] first, byte[] second)
        {
            int a = first == null ? 0 : first.Length;
            int b = second == null ? 0 : second.Length;
            if (a + b == 0)
            {
                return null;
            }
            byte[] buf = new byte[a + b];
            if (a > 0)
            {
                Array.Copy(first, 0, buf, 0, a);
            }
            if (b > 0)
            {
                Array.Copy(second, 0, buf, a, b);
            }
            return buf;
        }
    }
}

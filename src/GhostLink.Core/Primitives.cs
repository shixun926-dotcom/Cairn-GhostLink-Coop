using System;

namespace GhostLink
{
    /// <summary>
    /// 与引擎无关的三维向量。Unity 侧通过适配器与 UnityEngine.Vector3 互转。
    /// </summary>
    [Serializable]
    public struct Vec3
    {
        public float X;
        public float Y;
        public float Z;

        public Vec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static readonly Vec3 Zero = new Vec3(0f, 0f, 0f);

        public static Vec3 operator +(in Vec3 a, in Vec3 b)
        {
            return new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        }

        public static Vec3 operator -(in Vec3 a, in Vec3 b)
        {
            return new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        }

        public static Vec3 operator *(in Vec3 a, float s)
        {
            return new Vec3(a.X * s, a.Y * s, a.Z * s);
        }

        public static Vec3 Lerp(in Vec3 a, in Vec3 b, float t)
        {
            return new Vec3(
                a.X + (b.X - a.X) * t,
                a.Y + (b.Y - a.Y) * t,
                a.Z + (b.Z - a.Z) * t);
        }

        public float SqrMagnitude
        {
            get { return X * X + Y * Y + Z * Z; }
        }

        public float Magnitude
        {
            get { return (float)Math.Sqrt(X * X + Y * Y + Z * Z); }
        }

        public static float Distance(in Vec3 a, in Vec3 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            float dz = a.Z - b.Z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        public override string ToString()
        {
            return "(" + X.ToString("0.00") + ", " + Y.ToString("0.00") + ", " + Z.ToString("0.00") + ")";
        }
    }

    /// <summary>
    /// 与引擎无关的四元数。线路上以 4 x int16 量化传输（每轴 8 字节 -> 8 字节，误差约 3e-5）。
    /// </summary>
    [Serializable]
    public struct Quat
    {
        public float X;
        public float Y;
        public float Z;
        public float W;

        public Quat(float x, float y, float z, float w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }

        public static readonly Quat Identity = new Quat(0f, 0f, 0f, 1f);

        public static Quat Normalize(Quat q)
        {
            float m = (float)Math.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
            if (m < 1e-6f)
            {
                return Identity;
            }
            return new Quat(q.X / m, q.Y / m, q.Z / m, q.W / m);
        }

        public static float Dot(in Quat a, in Quat b)
        {
            return a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;
        }

        public static Quat FromYawDeg(float deg)
        {
            float half = deg * 0.5f * (float)Math.PI / 180f;
            return new Quat(0f, (float)Math.Sin(half), 0f, (float)Math.Cos(half));
        }

        public static Quat Slerp(in Quat a, in Quat b, float t)
        {
            float ax = a.X, ay = a.Y, az = a.Z, aw = a.W;
            float bx = b.X, by = b.Y, bz = b.Z, bw = b.W;

            float dot = ax * bx + ay * by + az * bz + aw * bw;
            if (dot < 0f)
            {
                bx = -bx;
                by = -by;
                bz = -bz;
                bw = -bw;
                dot = -dot;
            }

            if (dot > 0.9995f)
            {
                return Normalize(new Quat(
                    ax + (bx - ax) * t,
                    ay + (by - ay) * t,
                    az + (bz - az) * t,
                    aw + (bw - aw) * t));
            }

            if (dot > 1f)
            {
                dot = 1f;
            }

            float theta = (float)Math.Acos(dot);
            float sinTheta = (float)Math.Sin(theta);
            if (sinTheta <= 1e-6f)
            {
                return Normalize(a);
            }

            float wa = (float)Math.Sin((1f - t) * theta) / sinTheta;
            float wb = (float)Math.Sin(t * theta) / sinTheta;

            return new Quat(
                ax * wa + bx * wb,
                ay * wa + by * wb,
                az * wa + bz * wb,
                aw * wa + bw * wb);
        }

        private static short ToShort(float v)
        {
            float f = v * 32767f;
            if (f > 32767f)
            {
                f = 32767f;
            }
            if (f < -32767f)
            {
                f = -32767f;
            }
            return (short)Math.Round(f);
        }

        public void Pack(out short x, out short y, out short z, out short w)
        {
            Quat n = Normalize(this);
            x = ToShort(n.X);
            y = ToShort(n.Y);
            z = ToShort(n.Z);
            w = ToShort(n.W);
        }

        public static Quat Unpack(short x, short y, short z, short w)
        {
            return Normalize(new Quat(x / 32767f, y / 32767f, z / 32767f, w / 32767f));
        }

        public override string ToString()
        {
            return "(" + X.ToString("0.000") + ", " + Y.ToString("0.000") + ", " + Z.ToString("0.000") + ", " + W.ToString("0.000") + ")";
        }
    }

    /// <summary>
    /// 场景标识：由场景名的稳定哈希 + 进入次数组成。
    /// visit 在每次场景加载时自增，用于区分"同一场景的第几次进入"，
    /// 避免只按场景名判断存在性而导致的实体残留（评审 P0 项的可移植结论）。
    /// </summary>
    [Serializable]
    public struct SceneTag
    {
        public ushort SceneId;
        public ushort Visit;

        public SceneTag(ushort sceneId, ushort visit)
        {
            SceneId = sceneId;
            Visit = visit;
        }

        public bool SameScene(in SceneTag other)
        {
            return SceneId == other.SceneId;
        }

        public bool SameVisit(in SceneTag other)
        {
            return SceneId == other.SceneId && Visit == other.Visit;
        }

        public override string ToString()
        {
            return "scene:" + SceneId.ToString("x4") + "/v" + Visit;
        }
    }

    /// <summary>
    /// 稳定哈希：必须与对端算出一致的结果，因此不能用 string.GetHashCode()（每进程随机化）。
    /// </summary>
    public static class StableHash
    {
        public static ushort Fnv1a16(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }
            uint hash = 2166136261u;
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
            for (int i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash *= 16777619u;
            }
            ushort folded = (ushort)((hash >> 16) ^ (hash & 0xFFFF));
            return folded == 0 ? (ushort)1 : folded;
        }
    }

    /// <summary>
    /// 玩家基础状态位。弱联机阶段仅用于渲染提示；后续交互功能可在此扩展。
    /// 第 8 位及以上预留给扩展语义，需与 TLV 扩展块配合使用。
    /// </summary>
    [Flags]
    public enum PlayerFlags : ushort
    {
        None = 0,
        Grounded = 1 << 0,
        Climbing = 1 << 1,
        Gripping = 1 << 2,
        Falling = 1 << 3,
        Roped = 1 << 4,
        Sprinting = 1 << 5,
        Resting = 1 << 6,
        Dead = 1 << 7
    }

    /// <summary>
    /// 15 关键关节点姿态（相对根位置的偏移，单位：米）。
    /// 用于在攀爬/行走/下落等所有动作下精确映射人物肢体姿态。
    /// 关节顺序：
    /// 0:Hips, 1:Chest, 2:Head,
    /// 3:LeftUpperArm, 4:LeftLowerArm, 5:LeftHand,
    /// 6:RightUpperArm, 7:RightLowerArm, 8:RightHand,
    /// 9:LeftUpperLeg, 10:LeftLowerLeg, 11:LeftFoot,
    /// 12:RightUpperLeg, 13:RightLowerLeg, 14:RightFoot
    /// </summary>
    public sealed class SkeletonPose
    {
        public const int JointCount = 15;

        public byte CharacterId;
        public byte Mode;
        public readonly Vec3[] Joints = new Vec3[JointCount];

        public SkeletonPose Clone()
        {
            SkeletonPose copy = new SkeletonPose();
            copy.CharacterId = CharacterId;
            copy.Mode = Mode;
            Array.Copy(Joints, copy.Joints, JointCount);
            return copy;
        }
    }
}

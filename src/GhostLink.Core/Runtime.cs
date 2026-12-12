using System;
using System.Diagnostics;

namespace GhostLink
{
    public interface ILog
    {
        void Info(string message);
        void Warn(string message);
        void Debug(string message);
    }

    public sealed class NullLog : ILog
    {
        public static readonly NullLog Instance = new NullLog();
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Debug(string message) { }
    }

    public sealed class ConsoleLog : ILog
    {
        public bool Verbose;

        public ConsoleLog(bool verbose)
        {
            Verbose = verbose;
        }

        public void Info(string message)
        {
            Console.WriteLine("[GhostLink] " + message);
        }

        public void Warn(string message)
        {
            Console.WriteLine("[GhostLink][WARN] " + message);
        }

        public void Debug(string message)
        {
            if (Verbose)
            {
                Console.WriteLine("[GhostLink][DBG ] " + message);
            }
        }
    }

    /// <summary>
    /// 单调毫秒时钟。所有时间戳只在本进程内比较，不要求跨机对时。
    /// </summary>
    public static class Clock
    {
        private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

        public static double NowMs
        {
            get { return Stopwatch.GetTimestamp() * TicksToMs; }
        }
    }
}

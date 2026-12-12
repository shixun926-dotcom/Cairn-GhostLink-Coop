using System;

namespace GhostLink
{
    /// <summary>
    /// 保守型发送速率控制器：多档（而非两档）切换。
    /// 升档条件严格（连续多个窗口低丢包、低时延），降档激进（一次超阈值即降两档），
    /// 目的是避免"顺滑/顿挫交替"的二值抖动，同时保证弱网下快速退让。
    /// 输入信号：对端回传的上行丢失率（主）+ 平均 RTT（辅）。
    /// </summary>
    public sealed class AdaptiveRateController
    {
        private static readonly int[] Steps = { 10, 12, 15, 18, 20, 24, 27, 30 };

        private const double EvalIntervalMs = 1500.0;
        private const double LossDownAggressive = 0.05;
        private const double LossDownGentle = 0.02;
        private const double RttDownAggressive = 400.0;
        private const double RttDownGentle = 250.0;
        private const double LossUpClear = 0.01;
        private const double RttUpClear = 150.0;
        private const int GoodWindowsBeforeUp = 2;

        private int _index;
        private double _lastEvalMs;
        private int _goodWindows;
        private int _badRttWindows;
        private int _lo;
        private int _hi;

        public int Current
        {
            get { return Steps[_index]; }
        }

        public int Changes { get; private set; }

        public void Configure(int initialTick, int minTick, int maxTick)
        {
            _lo = 0;
            _hi = Steps.Length - 1;

            while (Steps[_lo] < minTick && _lo < Steps.Length - 1)
            {
                _lo++;
            }
            while (Steps[_hi] > maxTick && _hi > 0)
            {
                _hi--;
            }
            if (_lo > _hi)
            {
                _lo = _hi;
            }

            _index = NearestIndex(initialTick);
            _lastEvalMs = 0.0;
            _goodWindows = 0;
            _badRttWindows = 0;
            Changes = 0;
        }

        private int NearestIndex(int tick)
        {
            int best = _lo;
            int bestDelta = int.MaxValue;
            for (int i = _lo; i <= _hi; i++)
            {
                int d = Math.Abs(Steps[i] - tick);
                if (d < bestDelta)
                {
                    bestDelta = d;
                    best = i;
                }
            }
            return best;
        }

        /// <summary>返回 true 表示速率发生了变化。</summary>
        public bool Update(double nowMs, double avgLoss, double avgRttMs, out int newTick)
        {
            newTick = Current;
            if (nowMs - _lastEvalMs < EvalIntervalMs)
            {
                return false;
            }
            _lastEvalMs = nowMs;

            int before = _index;

            // 丢包是强信号，立即反应；RTT 抖动大（单帧卡顿即可造成一次尖峰），
            // 必须连续两个窗口都超阈值才算拥塞，避免"一次尖峰掉两档"的误降速。
            bool rttHigh = avgRttMs > RttDownGentle;
            bool rttVeryHigh = avgRttMs > RttDownAggressive;
            _badRttWindows = rttHigh ? _badRttWindows + 1 : 0;

            if (avgLoss >= LossDownAggressive || (rttVeryHigh && _badRttWindows >= 2))
            {
                _goodWindows = 0;
                _badRttWindows = 0;
                _index = Math.Max(_lo, _index - 2);
            }
            else if (avgLoss >= LossDownGentle || (rttHigh && _badRttWindows >= 2))
            {
                _goodWindows = 0;
                _badRttWindows = 0;
                _index = Math.Max(_lo, _index - 1);
            }
            else if (avgLoss < LossUpClear && avgRttMs < RttUpClear)
            {
                _goodWindows++;
                if (_goodWindows >= GoodWindowsBeforeUp && _index < _hi)
                {
                    _index++;
                    _goodWindows = 0;
                }
            }
            else
            {
                _goodWindows = 0;
            }

            newTick = Current;
            if (_index != before)
            {
                Changes++;
                return true;
            }
            return false;
        }
    }
}

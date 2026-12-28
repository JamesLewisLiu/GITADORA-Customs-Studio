using System;

namespace GfdmChartEditor
{
    sealed class PreviewClock
    {
        double startedAt, previousFrame, previousSampleAt, lastSample, rate;
        bool waitingForAudio;
        public double Position { get; private set; }

        public void Start(double position, double now, bool audioActive)
        {
            Position = lastSample = position;
            startedAt = previousFrame = previousSampleAt = now;
            waitingForAudio = audioActive;
            rate = 1;
        }

        public double Update(double now, bool audioActive, double? audioPosition)
        {
            double elapsed = Math.Max(0, now - previousFrame);
            previousFrame = now;
            if (!audioActive)
            {
                waitingForAudio = false;
                rate = 1;
                return Position += elapsed;
            }

            // Ignore an old media position briefly reported after seeking.
            bool fresh = audioPosition.HasValue && audioPosition.Value > lastSample &&
                audioPosition.Value <= Position + (waitingForAudio ? now - startedAt + 0.10 : Math.Max(0.25, elapsed + 0.10));
            if (waitingForAudio)
            {
                if (fresh)
                {
                    lastSample = Position = audioPosition.Value;
                    previousSampleAt = now;
                    waitingForAudio = false;
                    return Position;
                }
                if (now - startedAt < 0.35) return Position;
                waitingForAudio = false;
            }

            double predicted = Position + elapsed;
            if (fresh)
            {
                lastSample = audioPosition.Value;
                previousSampleAt = now;
                // Device positions arrive in steps. Correct the speed between readings so
                // one audio update cannot turn into a visible jump or move notes backwards.
                double error = lastSample - predicted;
                rate = 1 + Math.Max(-0.12, Math.Min(0.12, error * 4));
            }
            else if (now - previousSampleAt > 0.25) rate = 1;
            return Position += elapsed * rate;
        }
    }
}

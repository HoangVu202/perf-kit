using System;
using System.Collections;
using UnityEngine;

namespace Bravestars.Automation
{
    /// <summary>Helpers shared by command contexts and the contexts of tools built on top (e.g. PerfKit scenarios). All waits use unscaled time.</summary>
    public abstract class AutomationContext
    {
        readonly Action<string> logSink;

        /// <param name="logSink">Receives every <see cref="Log"/> line (with its prefix), e.g. an on-device log buffer. Optional.</param>
        protected AutomationContext(Action<string> logSink)
        {
            this.logSink = logSink;
        }

        /// <summary>True once <see cref="Fail"/> was called.</summary>
        public bool Failed { get; private set; }
        public string FailReason { get; private set; }

        /// <summary>The user or a remote client stopped the run. Long loops should check it and end quickly.</summary>
        public abstract bool Cancelled { get; }

        /// <summary>Marks the current command (or the tool's current unit of work) as failed. The runner stops it.</summary>
        public virtual void Fail(string reason)
        {
            if (Failed)
                return;
            Failed = true;
            FailReason = string.IsNullOrEmpty(reason) ? "failed" : reason;
        }

        public void Log(string message)
        {
            logSink?.Invoke(LogPrefix() + message);
            Debug.Log(LogTag + " " + LogPrefix() + message);
        }

        /// <summary>Tag of the Unity console line written by <see cref="Log"/>.</summary>
        protected virtual string LogTag => "[Automation]";

        protected virtual string LogPrefix() => "";

        public IEnumerator WaitSeconds(float seconds)
        {
            var end = Time.realtimeSinceStartupAsDouble + seconds;
            while (Time.realtimeSinceStartupAsDouble < end && !Cancelled && !Failed)
                yield return null;
        }

        public IEnumerator WaitFrames(int frames)
        {
            for (var i = 0; i < frames && !Cancelled && !Failed; i++)
                yield return null;
        }

        /// <summary>Waits until <paramref name="condition"/> is true. A positive timeout fails with <paramref name="what"/>.</summary>
        public IEnumerator WaitUntil(Func<bool> condition, float timeoutSeconds = -1f, string what = null)
        {
            var start = Time.realtimeSinceStartupAsDouble;
            while (!Cancelled && !Failed)
            {
                bool done;
                try
                {
                    done = condition();
                }
                catch (Exception e)
                {
                    Fail("condition threw " + e.GetType().Name + ": " + e.Message);
                    yield break;
                }

                if (done)
                    yield break;
                if (timeoutSeconds > 0 && Time.realtimeSinceStartupAsDouble - start > timeoutSeconds)
                {
                    Fail("timeout after " + timeoutSeconds + " s waiting for " + (what ?? "condition"));
                    yield break;
                }
                yield return null;
            }
        }
    }
}

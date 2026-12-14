using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Bravestars.Automation
{
    /// <summary>
    /// Runs a coroutine tree (nested IEnumerators flattened on an explicit stack) so it can be stopped from outside:
    /// timeout, cancellation, failure. Exceptions thrown by user code become a failure instead of killing the runner.
    /// </summary>
    public static class CoroutineDriver
    {
        public static IEnumerator Drive(IEnumerator root, float timeoutSeconds, Func<bool> shouldStop, Action<string> fail)
        {
            if (root == null)
                yield break;

            var stack = new Stack<IEnumerator>();
            stack.Push(root);
            var start = Time.realtimeSinceStartupAsDouble;

            while (stack.Count > 0)
            {
                if (shouldStop != null && shouldStop())
                    yield break;
                if (timeoutSeconds > 0 && Time.realtimeSinceStartupAsDouble - start > timeoutSeconds)
                {
                    fail?.Invoke("timeout after " + timeoutSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s");
                    yield break;
                }

                var top = stack.Peek();
                bool moved;
                try
                {
                    moved = top.MoveNext();
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[Automation] Exception inside automation code: " + e);
                    fail?.Invoke(e.GetType().Name + ": " + e.Message);
                    yield break;
                }

                if (!moved)
                {
                    stack.Pop();
                    continue;
                }

                switch (top.Current)
                {
                    case null:
                        yield return null;
                        break;
                    case IEnumerator nested: // includes CustomYieldInstruction
                        stack.Push(nested);
                        break;
                    case AsyncOperation operation:
                        while (!operation.isDone)
                        {
                            if (shouldStop != null && shouldStop())
                                yield break;
                            if (timeoutSeconds > 0 && Time.realtimeSinceStartupAsDouble - start > timeoutSeconds)
                            {
                                fail?.Invoke("timeout after " + timeoutSeconds + " s (async operation)");
                                yield break;
                            }
                            yield return null;
                        }
                        break;
                    case YieldInstruction instruction: // WaitForSeconds, WaitForEndOfFrame, Coroutine...
                        yield return instruction;
                        break;
                    default:
                        yield return null;
                        break;
                }
            }
        }
    }
}

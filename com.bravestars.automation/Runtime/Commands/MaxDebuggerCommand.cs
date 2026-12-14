using System;
using System.Collections;
using System.Reflection;
using UnityEngine;

namespace Bravestars.Automation
{
    /// <summary>
    /// Opens AppLovin MAX's Mediation Debugger, whose Test Mode switch puts this device on test ads (the CLI's
    /// "perfkit max-test-mode" presses it and restarts the app). MAX is found by reflection: the package does not depend on
    /// it, and in a game without MAX the command fails with a clear message.
    /// </summary>
    internal sealed class MaxDebuggerCommand : AutomationCommand
    {
        public override string Id => "ads.max_debugger";
        public override string Description =>
            "Mở Mediation Debugger của AppLovin MAX (chờ MAX khởi tạo xong). Trong đó có công tắc Test Mode cho máy này. " +
            "Game không dùng MAX thì báo lỗi.";
        public override CommandParam[] Parameters => new[] { CommandParam.Float("wait_init", "Số giây tối đa chờ MAX khởi tạo", 60f) };
        public override float DefaultTimeout => 120f;

        const BindingFlags StaticPublic = BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy;

        public override IEnumerator Execute(CommandContext ctx)
        {
            var maxSdk = FindMaxSdk();
            var show = maxSdk?.GetMethod("ShowMediationDebugger", StaticPublic, null, Type.EmptyTypes, null);
            if (show == null)
            {
                ctx.Fail("AppLovin MAX (MaxSdk.ShowMediationDebugger) not found in this build");
                yield break;
            }

            var isInitialized = maxSdk.GetMethod("IsInitialized", StaticPublic, null, Type.EmptyTypes, null);
            if (isInitialized != null)
            {
                yield return ctx.WaitUntil(() => (bool)isInitialized.Invoke(null, null), Mathf.Max(1f, ctx.ArgOr("wait_init", 60f)),
                    "MAX initialized");
                if (ctx.Failed)
                    yield break;
            }

            show.Invoke(null, null);
            ctx.Log("Mediation Debugger opened");
            yield return null;
        }

        internal static Type FindMaxSdk()
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = assembly.GetType("MaxSdk", false);
                if (type != null)
                    return type;
            }
            return null;
        }
    }
}

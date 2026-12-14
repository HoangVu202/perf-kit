using System;
using System.Collections;

namespace Bravestars.Automation
{
    /// <summary>
    /// One action a tool (a PerfKit scenario, an overlay, a remote client...) can run. Id convention:
    /// "&lt;domain&gt;.&lt;verb&gt;", lower case, e.g. "ui.open", "level.start".
    /// Rules: Execute ends only once the target state is really reached; it never throws (call ctx.Fail);
    /// it waits with the ctx helpers so the runner can apply the timeout.
    /// </summary>
    public interface IAutomationCommand
    {
        string Id { get; }
        string Description { get; }
        CommandParam[] Parameters { get; }
        /// <summary>Seconds. The runner fails the command when it runs longer.</summary>
        float DefaultTimeout { get; }
        IEnumerator Execute(CommandContext ctx);
    }

    /// <summary>Base class with defaults: no parameters, 30 s timeout.</summary>
    public abstract class AutomationCommand : IAutomationCommand
    {
        public abstract string Id { get; }
        public virtual string Description => "";
        public virtual CommandParam[] Parameters => Array.Empty<CommandParam>();
        public virtual float DefaultTimeout => 30f;
        public abstract IEnumerator Execute(CommandContext ctx);
    }

    /// <summary>
    /// Marks an assembly that registers its own commands in code (as built-ins of the registry it builds), usually
    /// because they need constructor arguments. The Editor scan and the code generator skip such assemblies.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly)]
    public sealed class SelfRegisteredCommandsAttribute : Attribute
    {
    }
}

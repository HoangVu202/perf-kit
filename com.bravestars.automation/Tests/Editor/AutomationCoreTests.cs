using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Bravestars.Automation.Tests
{
    public class AutomationCoreTests
    {
        sealed class DuplicateWaitCommand : AutomationCommand
        {
            public override string Id => "app.wait";
            public override IEnumerator Execute(CommandContext ctx) { yield break; }
        }

        [Test]
        public void CommandParam_ParsesInvariantText()
        {
            Assert.IsTrue(CommandParam.Float("x", "").TryParse("1.5", out var f));
            Assert.AreEqual(1.5f, (float)f);
            Assert.IsTrue(CommandParam.Int("x", "").TryParse(" 42 ", out var i));
            Assert.AreEqual(42, (int)i);
            Assert.IsTrue(CommandParam.Bool("x", "").TryParse("TRUE", out var b));
            Assert.AreEqual(true, b);
            Assert.IsFalse(CommandParam.Int("x", "").TryParse("4.2", out _));
            Assert.IsFalse(CommandParam.Bool("x", "").TryParse("yes", out _));
        }

        [Test]
        public void ArgConvert_HandlesBoxedNumbersAndStrings()
        {
            Assert.IsTrue(CommandArgConvert.TryConvert<float>(3, out var f));
            Assert.AreEqual(3f, f);
            Assert.IsTrue(CommandArgConvert.TryConvert<int>("7", out var i));
            Assert.AreEqual(7, i);
            Assert.IsTrue(CommandArgConvert.TryConvert<string>(2.5, out var s));
            Assert.AreEqual("2.5", s);
            Assert.IsFalse(CommandArgConvert.TryConvert<int>("abc", out _));
            Assert.IsFalse(CommandArgConvert.TryConvert<int>(null, out _));
        }

        [Test]
        public void Registry_ReportsDuplicateIdsAndFlagsBuiltins()
        {
            var registry = new CommandRegistry();
            foreach (var command in BuiltinCommands.Create())
                registry.AddBuiltin(command);
            var duplicate = new DuplicateWaitCommand();
            registry.AddCommand(duplicate);

            Assert.IsTrue(registry.Errors.Any(e => e.Contains("duplicate command id 'app.wait'")));
            Assert.IsTrue(registry.TryGetCommand("scene.load", out var sceneLoad));
            Assert.IsTrue(registry.IsBuiltin(sceneLoad));
            Assert.IsTrue(registry.TryGetCommand("app.wait", out var wait));
            Assert.AreNotSame(duplicate, wait);
            Assert.IsFalse(registry.HasCommand("game.not_there"));
        }

        [Test]
        public void Registry_BuildAddsToolBuiltinsAndSkipsTestAssemblies()
        {
            var registry = CommandRegistry.Build(new IAutomationCommand[] { new ToolCommand() });

            Assert.IsTrue(registry.TryGetCommand("tool.ping", out var tool));
            Assert.IsTrue(registry.IsBuiltin(tool));
            Assert.IsTrue(registry.HasCommand("app.set_fps_cap"));
            Assert.IsFalse(registry.Errors.Any(e => e.Contains(typeof(DuplicateWaitCommand).FullName)));
        }

        sealed class ToolCommand : AutomationCommand
        {
            public override string Id => "tool.ping";
            public override IEnumerator Execute(CommandContext ctx) { yield break; }
        }

        [Test]
        public void CoroutineDriver_FlattensNestedAndReportsExceptions()
        {
            var steps = new List<string>();
            IEnumerator Inner()
            {
                steps.Add("inner");
                yield return null;
                throw new InvalidOperationException("boom");
            }
            IEnumerator Outer()
            {
                steps.Add("outer");
                yield return Inner();
                steps.Add("never");
            }

            string failure = null;
            var driver = CoroutineDriver.Drive(Outer(), 0f, () => false, r => failure = r);
            var guard = 0;
            while (driver.MoveNext() && guard++ < 10) { }

            CollectionAssert.AreEqual(new[] { "outer", "inner" }, steps);
            StringAssert.Contains("boom", failure);
        }

        [Test]
        public void CoroutineDriver_StopsWhenAskedTo()
        {
            var ticks = 0;
            IEnumerator Forever()
            {
                while (true)
                {
                    ticks++;
                    yield return null;
                }
            }

            var driver = CoroutineDriver.Drive(Forever(), 0f, () => ticks >= 3, null);
            var guard = 0;
            while (driver.MoveNext() && guard++ < 100) { }
            Assert.AreEqual(3, ticks);
        }

        [Test]
        public void Executor_RunsCommandAndReportsMissingArguments()
        {
            var registry = new CommandRegistry();
            foreach (var command in BuiltinCommands.Create())
                registry.AddBuiltin(command);
            var executor = new CommandExecutor(registry, null);
            var started = new List<string>();
            var finished = new List<CommandRun>();
            executor.Started += run => started.Add(run.CommandId);
            executor.Finished += run => finished.Add(run);

            var missing = new CommandRun();
            Drain(executor.Execute("app.set_fps_cap", null, () => false, missing));
            Assert.IsTrue(missing.Failed);
            StringAssert.Contains("missing argument 'fps'", missing.FailReason);

            var unknown = new CommandRun();
            Drain(executor.Execute("game.not_there", null, () => false, unknown));
            StringAssert.Contains("unknown command", unknown.FailReason);

            var ok = new CommandRun();
            Drain(executor.Execute("app.wait_frames", new Dictionary<string, object> { { "frames", 2 } }, () => false, ok));
            Assert.IsTrue(ok.Done);
            Assert.IsFalse(ok.Failed, ok.FailReason);

            CollectionAssert.AreEqual(new[] { "app.wait_frames" }, started);
            Assert.AreEqual(1, finished.Count);
        }

        static void Drain(IEnumerator routine)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(routine);
            var guard = 0;
            while (stack.Count > 0 && guard++ < 1000)
            {
                var top = stack.Peek();
                if (!top.MoveNext())
                    stack.Pop();
                else if (top.Current is IEnumerator nested)
                    stack.Push(nested);
            }
        }
    }
}

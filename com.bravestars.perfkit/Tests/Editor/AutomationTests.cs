using System.Collections;
using System.Linq;
using Bravestars.Automation;
using NUnit.Framework;
using UnityEngine;

namespace Bravestars.Perf.Tests
{
    public class AutomationTests
    {
        sealed class WaitCommand : AutomationCommand
        {
            public override string Id => "app.wait";
            public override IEnumerator Execute(CommandContext ctx) { yield break; }
        }

        sealed class FpsCommand : AutomationCommand
        {
            public override string Id => "app.set_fps_cap";
            public override CommandParam[] Parameters => new[] { CommandParam.Int("fps", "FPS") };
            public override IEnumerator Execute(CommandContext ctx) { yield break; }
        }

        sealed class DuplicateScenario : PerfScenario
        {
            public override string Id => "needs_missing";
            public override IEnumerator Run(ScenarioContext ctx) { yield break; }
        }

        sealed class NeedsMissingScenario : PerfScenario
        {
            public override string Id => "needs_missing";
            public override ScenarioOptions Options => new ScenarioOptions
            {
                RequiredCommands = new[] { "app.wait", "game.not_there" },
                RecoveryCommand = "game.recover",
            };
            public override IEnumerator Run(ScenarioContext ctx) { yield break; }
        }

        static PerfRegistry RegistryWithBuiltins()
        {
            var commands = new CommandRegistry();
            commands.AddBuiltin(new WaitCommand());
            commands.AddBuiltin(new FpsCommand());
            return new PerfRegistry(commands);
        }

        [Test]
        public void Registry_ReportsDuplicateScenariosAndMissingCommands()
        {
            var registry = RegistryWithBuiltins();
            var scenario = new NeedsMissingScenario();
            registry.AddScenario(scenario);
            registry.AddScenario(new DuplicateScenario());

            Assert.IsTrue(registry.Errors.Any(e => e.Contains("duplicate scenario id 'needs_missing'")));
            CollectionAssert.AreEqual(new[] { "game.not_there", "game.recover" }, registry.MissingCommands(scenario));
            Assert.IsTrue(registry.TryGetCommand("app.wait", out _));
        }

        [Test]
        public void Registry_ManifestListsBuiltinsWithParameters()
        {
            var registry = RegistryWithBuiltins();
            registry.AddScenario(new NeedsMissingScenario());
            var w = new PerfJsonWriter();
            registry.WriteManifestJson(w);
            var json = w.ToString();

            StringAssert.Contains("\"id\":\"app.set_fps_cap\",\"builtin\":true", json);
            StringAssert.Contains("\"name\":\"fps\",\"type\":\"int\",\"required\":true", json);
            StringAssert.Contains("\"missingCommands\":[\"game.not_there\",\"game.recover\"]", json);
        }

        [Test]
        public void Registry_BuildIncludesPerfAndGenericBuiltins()
        {
            var registry = PerfRegistry.Build(null);

            Assert.IsTrue(registry.TryGetCommand("perf.snapshot", out var snapshot));
            Assert.IsTrue(registry.IsBuiltin(snapshot));
            Assert.IsTrue(registry.TryGetCommand("scene.load", out var sceneLoad));
            Assert.IsTrue(registry.IsBuiltin(sceneLoad));
        }

        [Test]
        public void ErrorHash_IgnoresLineNumbersButNotMethods()
        {
            const string stackA = "Game.Shop.Open () (at Assets/Shop.cs:10)\nGame.Ui.Click () (at Assets/Ui.cs:5)";
            const string stackB = "Game.Shop.Open () (at Assets/Shop.cs:12)\nGame.Ui.Click () (at Assets/Ui.cs:9)";
            const string stackC = "Game.Shop.Close () (at Assets/Shop.cs:10)\nGame.Ui.Click () (at Assets/Ui.cs:5)";
            var a = ErrorWatcher.Hash(LogType.Exception, "NullReferenceException: x", stackA);
            Assert.AreEqual(a, ErrorWatcher.Hash(LogType.Exception, "NullReferenceException: y", stackB));
            Assert.AreNotEqual(a, ErrorWatcher.Hash(LogType.Exception, "NullReferenceException: x", stackC));
            Assert.AreEqual(ErrorWatcher.Hash(LogType.Error, "item 12 missing", ""), ErrorWatcher.Hash(LogType.Error, "item 7 missing", null));
        }

        [Test]
        public void RemoteTokenizer_KeepsQuotedValues()
        {
            CollectionAssert.AreEqual(new[] { "run", "ui.open", "screen=Daily Shop", "x=1" },
                RemoteCommands.Tokenize("run ui.open \"screen=Daily Shop\"  x=1"));
        }

        [Test]
        public void LoopResult_WritesNullForUnavailableCounters()
        {
            var w = new PerfJsonWriter();
            new LoopResult { Index = 2, Time = 10.5, ManagedHeapBytes = 1024, SystemUsedBytes = -1 }.WriteJson(w);
            var json = w.ToString();
            StringAssert.Contains("\"loop\":2", json);
            StringAssert.Contains("\"managedHeapBytes\":1024", json);
            StringAssert.Contains("\"systemUsedBytes\":null", json);
        }
    }
}

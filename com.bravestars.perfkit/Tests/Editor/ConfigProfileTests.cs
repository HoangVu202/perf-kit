using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Bravestars.Perf.Tests
{
    public class ConfigProfileTests
    {
        PerfKitConfig config;

        [SetUp]
        public void SetUp() => config = PerfKitConfig.CreateDefault();

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(config);

        void Validate() =>
            typeof(PerfKitConfig).GetMethod("OnValidate", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(config, null);

        [Test]
        public void FieldDefaultsMatchTheQaPreset()
        {
            var fresh = PerfKitConfig.CreateDefault();
            fresh.ApplyProfilePreset(PerfKitProfile.QA);
            Assert.AreEqual(JsonUtility.ToJson(fresh), JsonUtility.ToJson(config));
            Object.DestroyImmediate(fresh);
        }

        [Test]
        public void PresetsDiffer()
        {
            config.ApplyProfilePreset(PerfKitProfile.QA);
            Assert.IsFalse(config.showOverlayOnStart);
            Assert.IsTrue(config.showToggleButton);
            Assert.IsFalse(config.memorySnapshots);
            Assert.IsFalse(config.autoProfileOnHitch);

            config.ApplyProfilePreset(PerfKitProfile.Dev);
            Assert.IsTrue(config.showOverlayOnStart);
            Assert.IsTrue(config.memorySnapshots);
            Assert.IsTrue(config.autoProfileOnHitch);

            config.ApplyProfilePreset(PerfKitProfile.CI);
            Assert.IsFalse(config.showOverlayOnStart);
            Assert.IsFalse(config.showToggleButton);
            Assert.IsFalse(config.threeFingerTapToggle);
            Assert.IsTrue(config.memorySnapshots);
            Assert.IsFalse(config.autoProfileOnHitch);
            Assert.IsTrue(config.remoteControl);
        }

        [Test]
        public void ChangingProfileInInspectorAppliesPresetOnce()
        {
            config.profile = PerfKitProfile.Dev;
            Validate();
            Assert.IsTrue(config.memorySnapshots);

            // A manual edit after choosing the profile survives later validations.
            config.autoProfileOnHitch = false;
            Validate();
            Assert.IsFalse(config.autoProfileOnHitch);

            // Going back to QA really turns the Dev extras off again.
            config.profile = PerfKitProfile.QA;
            Validate();
            Assert.IsFalse(config.memorySnapshots);
            Assert.IsFalse(config.showOverlayOnStart);
        }

        [Test]
        public void ThresholdsAndRulesAreNotTouchedByPresets()
        {
            config.freezeThresholdSeconds = 7f;
            config.maxSnapshotsPerSession = 3;
            var rules = config.snapshotRules;
            config.ApplyProfilePreset(PerfKitProfile.CI);
            Assert.AreEqual(7f, config.freezeThresholdSeconds);
            Assert.AreEqual(3, config.maxSnapshotsPerSession);
            Assert.AreSame(rules, config.snapshotRules);
        }
    }
}

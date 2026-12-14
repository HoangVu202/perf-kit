using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace Bravestars.Perf.Tests
{
    public class UserSettingsTests
    {
        string path;
        PerfKitConfig config;

        [SetUp]
        public void SetUp()
        {
            path = Path.Combine(Path.GetTempPath(), "perfkit_settings_" + System.Guid.NewGuid().ToString("N") + ".json");
            config = PerfKitConfig.CreateDefault();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(config);
            if (File.Exists(path))
                File.Delete(path);
        }

        [Test]
        public void MissingOrBrokenFileGivesNull()
        {
            Assert.IsNull(PerfKitUserSettings.Load(path));
            File.WriteAllText(path, "{ not json");
            Assert.IsNull(PerfKitUserSettings.Load(path));
        }

        [Test]
        public void SavedSwitchesComeBackOnTheConfig()
        {
            var settings = new PerfKitUserSettings
            {
                autoStartMeasuring = true,
                hitchDetection = false,
                gcAndManagedMemory = true,
                memorySnapshots = true,
                remoteControl = false,
            };
            Assert.IsTrue(settings.Save(path, out var error), error);

            config.freezeThresholdSeconds = 9f;
            PerfKitUserSettings.Load(path).ApplyTo(config);

            Assert.IsTrue(config.autoStartMeasuring);
            Assert.IsFalse(config.hitchDetection);
            Assert.IsTrue(config.gcAndManagedMemory);
            Assert.IsTrue(config.memorySnapshots);
            Assert.IsFalse(config.remoteControl);
            Assert.AreEqual(9f, config.freezeThresholdSeconds, "thresholds stay with the asset");

            PerfKitUserSettings.Delete(path);
            Assert.IsFalse(File.Exists(path));
        }
    }
}

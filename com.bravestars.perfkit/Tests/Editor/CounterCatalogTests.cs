using System;
using NUnit.Framework;

namespace Bravestars.Perf.Tests
{
    public class CounterCatalogTests
    {
        [Test]
        public void BoundRecordersActuallyRun()
        {
            using var catalog = new CounterCatalog();
            catalog.Scan(Array.Empty<string>());
            catalog.StartRecording();

            var bound = 0;
            foreach (Metric metric in Enum.GetValues(typeof(Metric)))
            {
                if (!catalog.IsAvailable(metric))
                    continue;
                bound++;
                // A recorder created without StartImmediately is valid but never records: every value reads 0.
                Assert.IsTrue(catalog.IsRunning(metric), metric + " is bound but its recorder is not running");
            }
            Assert.Greater(bound, 0, "no profiler counter bound in the Editor");
        }

        [Test]
        public void CpuCategoriesBindPlayerLoopMarkers()
        {
            using var catalog = new CounterCatalog();
            catalog.Scan(Array.Empty<string>());
            catalog.StartRecording();

            // PlayerLoop markers are registered in the Editor too; these exist in every Unity 6 player loop.
            Assert.IsTrue(catalog.IsCpuCategoryAvailable(CpuCategories.Scripts));
            Assert.IsTrue(catalog.IsCpuCategoryAvailable(CpuCategories.Physics));
            Assert.IsTrue(catalog.IsCpuCategoryAvailable(CpuCategories.Gc));
            Assert.GreaterOrEqual(catalog.GetCpuMs(CpuCategories.Scripts), 0f);

            catalog.StopRecording();
            Assert.AreEqual(-1f, catalog.GetCpuMs(CpuCategories.Scripts));
        }
    }
}

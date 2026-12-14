// Pure logic: no UnityEngine usage (unit-tested from the CLI test project).
#nullable disable
namespace Bravestars.Perf
{
    /// <summary>One row of frames.csv. Negative values mean "not available in this build".</summary>
    public struct FrameSample
    {
        public int Frame;
        /// <summary>Seconds since the session started.</summary>
        public double Time;
        public float DeltaMs;
        public float MainThreadMs;
        public float RenderThreadMs;
        public long GcAllocBytes;
        public long GcAllocCount;
        public int GcCount;
        public long ManagedHeapBytes;
        public long TotalReservedBytes;
        public long SystemUsedBytes;
        public long GcReservedBytes;
        public long GfxUsedBytes;
        public long DrawCalls;
        public long SetPassCalls;
        public long Batches;
        public long Triangles;
        public long Vertices;
        /// <summary><see cref="FrameFlagBits"/>.</summary>
        public int Flags;

        // Main-thread ms per CpuCategories entry, in the same order.
        public float CpuScriptsMs;
        public float CpuRenderMs;
        public float CpuUiMs;
        public float CpuPhysicsMs;
        public float CpuAnimMs;
        public float CpuLoadingMs;
        public float CpuWaitMs;
        public float CpuGcMs;
        public float CpuEditorMs;

        /// <summary>
        /// GPU time of a recent frame (FrameTimingManager). It arrives a few frames late, so it belongs to an earlier row.
        /// </summary>
        public float GpuMs;

        // Ms per RenderBreakdown item, in the same order.
        public float Rb0, Rb1, Rb2, Rb3, Rb4, Rb5, Rb6, Rb7, Rb8, Rb9;

        public float GetRender(int item)
        {
            switch (item)
            {
                case 0: return Rb0;
                case 1: return Rb1;
                case 2: return Rb2;
                case 3: return Rb3;
                case 4: return Rb4;
                case 5: return Rb5;
                case 6: return Rb6;
                case 7: return Rb7;
                case 8: return Rb8;
                case 9: return Rb9;
                default: return -1f;
            }
        }

        public void SetRender(int item, float ms)
        {
            switch (item)
            {
                case 0: Rb0 = ms; break;
                case 1: Rb1 = ms; break;
                case 2: Rb2 = ms; break;
                case 3: Rb3 = ms; break;
                case 4: Rb4 = ms; break;
                case 5: Rb5 = ms; break;
                case 6: Rb6 = ms; break;
                case 7: Rb7 = ms; break;
                case 8: Rb8 = ms; break;
                case 9: Rb9 = ms; break;
            }
        }

        /// <summary>Marks every RenderBreakdown item as not available.</summary>
        public void ClearRender()
        {
            for (var i = 0; i < RenderBreakdown.Count; i++)
                SetRender(i, -1f);
        }

        public float GetCpu(int category)
        {
            switch (category)
            {
                case CpuCategories.Scripts: return CpuScriptsMs;
                case CpuCategories.Rendering: return CpuRenderMs;
                case CpuCategories.Ui: return CpuUiMs;
                case CpuCategories.Physics: return CpuPhysicsMs;
                case CpuCategories.Animation: return CpuAnimMs;
                case CpuCategories.Loading: return CpuLoadingMs;
                case CpuCategories.Wait: return CpuWaitMs;
                case CpuCategories.Gc: return CpuGcMs;
                case CpuCategories.Editor: return CpuEditorMs;
                default: return -1f;
            }
        }

        public void SetCpu(int category, float ms)
        {
            switch (category)
            {
                case CpuCategories.Scripts: CpuScriptsMs = ms; break;
                case CpuCategories.Rendering: CpuRenderMs = ms; break;
                case CpuCategories.Ui: CpuUiMs = ms; break;
                case CpuCategories.Physics: CpuPhysicsMs = ms; break;
                case CpuCategories.Animation: CpuAnimMs = ms; break;
                case CpuCategories.Loading: CpuLoadingMs = ms; break;
                case CpuCategories.Wait: CpuWaitMs = ms; break;
                case CpuCategories.Gc: CpuGcMs = ms; break;
                case CpuCategories.Editor: CpuEditorMs = ms; break;
            }
        }

        /// <summary>Marks every CPU category as not available.</summary>
        public void ClearCpu()
        {
            for (var i = 0; i < CpuCategories.Count; i++)
                SetCpu(i, -1f);
        }

        public bool IsExcluded => (Flags & FrameFlagBits.ExcludedMask) != 0;
        public bool IsHitch => (Flags & FrameFlagBits.Hitch) != 0;

        /// <summary>Formats the sample as one CSV line (including '\n') without allocating. Returns the length.</summary>
        public int FormatCsvLine(char[] buffer)
        {
            var p = 0;
            CsvNumberFormat.AppendLong(buffer, ref p, Frame); buffer[p++] = ',';
            CsvNumberFormat.AppendFixed3(buffer, ref p, Time); buffer[p++] = ',';
            CsvNumberFormat.AppendFixed3(buffer, ref p, DeltaMs); buffer[p++] = ',';
            CsvNumberFormat.AppendOptionalFixed3(buffer, ref p, MainThreadMs); buffer[p++] = ',';
            CsvNumberFormat.AppendOptionalFixed3(buffer, ref p, RenderThreadMs); buffer[p++] = ',';
            CsvNumberFormat.AppendOptional(buffer, ref p, GcAllocBytes); buffer[p++] = ',';
            CsvNumberFormat.AppendOptional(buffer, ref p, GcAllocCount); buffer[p++] = ',';
            CsvNumberFormat.AppendOptional(buffer, ref p, GcCount); buffer[p++] = ',';
            CsvNumberFormat.AppendOptional(buffer, ref p, ManagedHeapBytes); buffer[p++] = ',';
            CsvNumberFormat.AppendOptional(buffer, ref p, TotalReservedBytes); buffer[p++] = ',';
            CsvNumberFormat.AppendOptional(buffer, ref p, SystemUsedBytes); buffer[p++] = ',';
            CsvNumberFormat.AppendOptional(buffer, ref p, GcReservedBytes); buffer[p++] = ',';
            CsvNumberFormat.AppendOptional(buffer, ref p, GfxUsedBytes); buffer[p++] = ',';
            CsvNumberFormat.AppendOptional(buffer, ref p, DrawCalls); buffer[p++] = ',';
            CsvNumberFormat.AppendOptional(buffer, ref p, SetPassCalls); buffer[p++] = ',';
            CsvNumberFormat.AppendOptional(buffer, ref p, Batches); buffer[p++] = ',';
            CsvNumberFormat.AppendOptional(buffer, ref p, Triangles); buffer[p++] = ',';
            CsvNumberFormat.AppendOptional(buffer, ref p, Vertices); buffer[p++] = ',';
            CsvNumberFormat.AppendLong(buffer, ref p, Flags);
            for (var i = 0; i < CpuCategories.Count; i++)
            {
                buffer[p++] = ',';
                CsvNumberFormat.AppendOptionalFixed3(buffer, ref p, GetCpu(i));
            }
            buffer[p++] = ',';
            CsvNumberFormat.AppendOptionalFixed3(buffer, ref p, GpuMs);
            for (var i = 0; i < RenderBreakdown.Count; i++)
            {
                buffer[p++] = ',';
                CsvNumberFormat.AppendOptionalFixed3(buffer, ref p, GetRender(i));
            }
            buffer[p++] = '\n';
            return p;
        }

        /// <summary>Upper bound of one formatted line, for sizing buffers.</summary>
        public const int MaxCsvLineLength = 39 * 24;
    }
}

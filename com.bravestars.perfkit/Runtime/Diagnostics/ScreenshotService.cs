using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bravestars.Perf
{
    /// <summary>
    /// Two modes. Normal captures (on error, on request) read the back buffer at end of frame, with a cooldown and a
    /// per-session limit. The ring buffer keeps a few small frames in memory via AsyncGPUReadback; when the main
    /// thread freezes, <see cref="FlushRing"/> (callable from any thread) writes them as JPG. Saved images are shrunk to
    /// <see cref="PerfKitConfig.screenshotMaxSize"/> on the long side.
    /// </summary>
    internal sealed class ScreenshotService : IDisposable
    {
        sealed class RingFrame
        {
            public byte[] Pixels;
            public int Width;
            public int Height;
            public double Time;
            public bool Valid;
        }

        readonly PerfKitConfig config;
        readonly PerfKitServices services;
        readonly object ringLock = new object();
        RingFrame[] ring;
        int ringNext;
        RenderTexture fullTexture;
        RenderTexture smallTexture;
        bool readbackInFlight;
        double nextRingTime;
        double lastCaptureTime = double.NegativeInfinity;
        volatile PerfSession session;
        volatile string pendingReason;

        public ScreenshotService(PerfKitConfig config, PerfKitServices services)
        {
            this.config = config;
            this.services = services;
            Enabled = config.screenshots;
            RingEnabled = config.screenshotRingBuffer && SystemInfo.supportsAsyncGPUReadback;
        }

        public bool Enabled { get; set; }
        public bool RingEnabled { get; }
        public bool Busy { get; private set; }
        public int Count { get; private set; }
        public string LastPath { get; private set; }

        public void Begin(PerfSession newSession)
        {
            session = newSession;
            Count = 0;
            LastPath = null;
            lastCaptureTime = double.NegativeInfinity;
            nextRingTime = 0;
            lock (ringLock)
            {
                ring = new RingFrame[Mathf.Clamp(config.ringBufferCount, 1, 10)];
                for (var i = 0; i < ring.Length; i++)
                    ring[i] = new RingFrame();
                ringNext = 0;
            }
        }

        public void End()
        {
            session = null;
            pendingReason = null;
            ReleaseTextures();
        }

        /// <summary>Thread-safe: asks for a capture on the next main-thread tick (used by the error watcher).</summary>
        public void RequestFromAnyThread(string reason) => pendingReason ??= reason;

        public bool TryCapture(string reason, bool ignoreCooldown, out string error)
        {
            error = null;
            var s = session;
            if (!Enabled)
                error = "screenshot module is off";
            else if (s == null)
                error = "not measuring";
            else if (Busy)
                error = "a screenshot is already being taken";
            else if (Count >= Math.Max(1, config.maxScreenshotsPerSession))
                error = "screenshot limit reached (" + config.maxScreenshotsPerSession + ")";
            else if (!ignoreCooldown && s.Now - lastCaptureTime < config.screenshotCooldownSeconds)
                error = "cooldown";
            if (error != null)
                return false;

            Busy = true;
            lastCaptureTime = s.Now;
            services.Host.StartCoroutine(Capture(s, reason));
            return true;
        }

        /// <summary>Main thread, every frame while measuring.</summary>
        public void Tick(double now)
        {
            if (session == null)
                return;

            var reason = pendingReason;
            if (reason != null)
            {
                pendingReason = null;
                TryCapture(reason, ignoreCooldown: false, out _);
            }

            if (RingEnabled && Enabled && !readbackInFlight && now >= nextRingTime)
            {
                nextRingTime = now + Math.Max(0.2f, config.ringBufferIntervalSeconds);
                services.Host.StartCoroutine(CaptureRing());
            }
        }

        /// <summary>Any thread (the watchdog calls it while the main thread is frozen). Returns the number of files written.</summary>
        public int FlushRing(string reason)
        {
            var s = session;
            if (s == null)
                return 0;

            RingFrame[] copy;
            lock (ringLock)
            {
                if (ring == null)
                    return 0;
                copy = new RingFrame[ring.Length];
                for (var i = 0; i < ring.Length; i++)
                {
                    var f = ring[(ringNext + i) % ring.Length];
                    copy[i] = f.Valid
                        ? new RingFrame { Pixels = (byte[])f.Pixels.Clone(), Width = f.Width, Height = f.Height, Time = f.Time, Valid = true }
                        : null;
                }
            }

            var written = 0;
            try
            {
                var dir = Path.Combine(s.Directory, ArtifactSchema.ScreenshotsDir);
                Directory.CreateDirectory(dir);
                foreach (var f in copy)
                {
                    if (f == null)
                        continue;
                    var extension = ImageEncoder.Encode(f.Pixels, f.Width, f.Height, config.screenshotJpegQuality, out var bytes);
                    var name = ArtifactSchema.SanitizeFolderName(reason) + "_t" + f.Time.ToString("0.0", CultureInfo.InvariantCulture) + extension;
                    File.WriteAllBytes(Path.Combine(dir, name), bytes);
                    written++;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PerfKit] Ring buffer flush failed: " + e.Message);
            }
            return written;
        }

        public void Dispose() => ReleaseTextures();

        IEnumerator Capture(PerfSession s, string reason)
        {
            yield return new WaitForEndOfFrame();
            Texture2D screen = null;
            Texture2D small = null;
            RenderTexture scaled = null;
            var previousActive = RenderTexture.active;
            try
            {
                if (session != s)
                    yield break;
                var start = s.Now;
                screen = ScreenCapture.CaptureScreenshotAsTexture();

                // Shrink on the GPU, then read back only the small image (aspect ratio kept).
                ImageEncoder.FitInside(screen.width, screen.height, config.screenshotMaxSize, out var width, out var height);
                var output = screen;
                if (width != screen.width || height != screen.height)
                {
                    scaled = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
                    Graphics.Blit(screen, scaled);
                    RenderTexture.active = scaled;
                    small = new Texture2D(width, height, TextureFormat.RGB24, false);
                    small.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                    small.Apply(false);
                    output = small;
                }
                var bytes = output.EncodeToJPG(Mathf.Clamp(config.screenshotJpegQuality, 1, 100));

                var dir = Path.Combine(s.Directory, ArtifactSchema.ScreenshotsDir);
                Directory.CreateDirectory(dir);
                var file = (Count + 1).ToString("00") + "_" + ArtifactSchema.SanitizeFolderName(reason) + ".jpg";
                var path = Path.Combine(dir, file);
                Task.Run(() =>
                {
                    try { File.WriteAllBytes(path, bytes); }
                    catch (Exception e) { Debug.LogWarning("[PerfKit] Screenshot write failed: " + e.Message); }
                });

                Count++;
                LastPath = path;
                var ms = (s.Now - start) * 1000.0;
                services.Events.EmitTool(BuiltinEventIds.ScreenshotTaken,
                    ("file", ArtifactSchema.ScreenshotsDir + "/" + file), ("reason", reason), ("ms", Math.Round(ms, 2)),
                    ("width", width), ("height", height), ("bytes", bytes.Length));
                services.MarkToolFreeze("screenshot", ms);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PerfKit] Screenshot failed: " + e.Message);
            }
            finally
            {
                RenderTexture.active = previousActive;
                if (scaled != null)
                    RenderTexture.ReleaseTemporary(scaled);
                if (small != null)
                    UnityEngine.Object.Destroy(small);
                if (screen != null)
                    UnityEngine.Object.Destroy(screen);
                Busy = false;
            }
        }

        IEnumerator CaptureRing()
        {
            readbackInFlight = true;
            yield return new WaitForEndOfFrame();
            try
            {
                if (session == null)
                {
                    readbackInFlight = false;
                    yield break;
                }

                EnsureTextures();
                ScreenCapture.CaptureScreenshotIntoRenderTexture(fullTexture);
                // The capture is upside down where UV starts at the top (D3D, Metal, Vulkan).
                if (SystemInfo.graphicsUVStartsAtTop)
                    Graphics.Blit(fullTexture, smallTexture, new Vector2(1f, -1f), new Vector2(0f, 1f));
                else
                    Graphics.Blit(fullTexture, smallTexture);
                AsyncGPUReadback.Request(smallTexture, 0, TextureFormat.RGBA32, OnReadback);
            }
            catch (Exception e)
            {
                readbackInFlight = false;
                Debug.LogWarning("[PerfKit] Ring buffer capture failed, disabled for this session: " + e.Message);
                nextRingTime = double.PositiveInfinity;
            }
        }

        void OnReadback(AsyncGPUReadbackRequest request)
        {
            readbackInFlight = false;
            var s = session;
            if (request.hasError || s == null)
                return;

            var data = request.GetData<byte>();
            lock (ringLock)
            {
                if (ring == null)
                    return;
                var slot = ring[ringNext];
                if (slot.Pixels == null || slot.Pixels.Length != data.Length)
                    slot.Pixels = new byte[data.Length];
                data.CopyTo(slot.Pixels);
                slot.Width = request.width;
                slot.Height = request.height;
                slot.Time = s.Now;
                slot.Valid = true;
                ringNext = (ringNext + 1) % ring.Length;
            }
        }

        void EnsureTextures()
        {
            if (fullTexture == null || fullTexture.width != Screen.width || fullTexture.height != Screen.height)
            {
                ReleaseTextures();
                fullTexture = new RenderTexture(Screen.width, Screen.height, 0, RenderTextureFormat.ARGB32) { name = "PerfKitScreen" };
                var width = Mathf.Clamp(config.ringBufferWidth, 64, 1024);
                var height = Mathf.Max(1, Mathf.RoundToInt(width * (float)Screen.height / Mathf.Max(1, Screen.width)));
                smallTexture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32) { name = "PerfKitRing" };
            }
        }

        void ReleaseTextures()
        {
            if (fullTexture != null)
            {
                fullTexture.Release();
                UnityEngine.Object.Destroy(fullTexture);
            }
            if (smallTexture != null)
            {
                smallTexture.Release();
                UnityEngine.Object.Destroy(smallTexture);
            }
            fullTexture = null;
            smallTexture = null;
        }
    }
}

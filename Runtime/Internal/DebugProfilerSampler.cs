#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Text;
using GameCore.Abstractions;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;

namespace GameCore.DebugTools
{
    public struct DebugMemoryBaseline
    {
        public bool Valid;
        public string CapturedAt;
        public float AllocatedMb;
        public float MonoMb;
        public int TextureCount;
        public int MaterialCount;
        public int MeshCount;
        public int AudioClipCount;
        public int ActivePoolCount;
    }

    /// <summary>
    /// Unity 6 ProfilerRecorder Telemetry + 4 Graph Histories (FPS, FrameMs, RAM MB, DrawCalls)
    /// + 1% Low FPS + Spike Detection + Memory Leak Diff Baseline Hunter (0 GC per frame!).
    /// </summary>
    public sealed class DebugProfilerSampler : IDisposable
    {
        public const int HistoryLength = 48;

        private ProfilerRecorder _drawCallsRec;
        private ProfilerRecorder _setPassRec;
        private ProfilerRecorder _batchesRec;
        private ProfilerRecorder _trianglesRec;
        private ProfilerRecorder _verticesRec;
        private ProfilerRecorder _mainThreadRec;
        private ProfilerRecorder _gcAllocRec;
        private ProfilerRecorder _texMemRec;
        private ProfilerRecorder _meshMemRec;

        private bool _started;
        private bool _detailedEnabled;
        private bool _disposed;
        private int _frameCounter;
        private float _sampleElapsed;
        private float _fpsSum;
        private int _fpsSamplesCount;

        public bool DetailedProfilingEnabled => _detailedEnabled;
        public bool GraphPaused { get; set; }
        public float Fps { get; private set; } = 60f;
        public float FpsMin { get; private set; } = 999f;
        public float FpsMax { get; private set; }
        public float FpsAvg => _fpsSamplesCount > 0 ? _fpsSum / _fpsSamplesCount : Fps;
        public float FpsOnePercentLow { get; private set; } = 60f;
        public float FrameMs { get; private set; } = 16.6f;
        public float MainThreadMs { get; private set; }
        public float MonoUsedMb { get; private set; }
        public float MonoHeapMb { get; private set; }
        public float AllocatedMb { get; private set; }
        public float ReservedMb { get; private set; }
        public float TextureMb { get; private set; }
        public float MeshMb { get; private set; }
        public long DrawCalls { get; private set; }
        public long SetPassCalls { get; private set; }
        public long Batches { get; private set; }
        public long Triangles { get; private set; }
        public long Vertices { get; private set; }
        public long GcAllocBytes { get; private set; }
        public int GcGen0 { get; private set; }
        public int GcGen1 { get; private set; }
        public int GcGen2 { get; private set; }

        public float[] FpsHistory { get; } = new float[HistoryLength];
        public float[] FrameMsHistory { get; } = new float[HistoryLength];
        public float[] MemoryMbHistory { get; } = new float[HistoryLength];
        public float[] DrawCallsHistory { get; } = new float[HistoryLength];
        public bool[] SpikeMarkers { get; } = new bool[HistoryLength];

        public DebugMemoryBaseline Baseline { get; private set; }

        private readonly float[] _fpsSortScratch = new float[HistoryLength];

        public DebugProfilerSampler()
        {
            for (int i = 0; i < HistoryLength; i++)
            {
                FpsHistory[i] = 60f;
                FrameMsHistory[i] = 16.6f;
            }
            // Lazy-start: do NOT start 9 heavy ProfilerRecorders until Debug panel / System tab is opened!
        }

        /// <summary>
        /// Toggles the 9 Unity ProfilerRecorders &amp; memory/graph sampling.
        /// OFF while panel is closed (pure FPS counter = ~0 overhead on mobile);
        /// ON when panel is open or when capturing a Bug Report.
        /// </summary>
        public void SetDetailedProfilingEnabled(bool enabled)
        {
            if (_disposed || _detailedEnabled == enabled) return;
            _detailedEnabled = enabled;

            if (enabled)
            {
                StartRecorders();
            }
            else
            {
                StopRecorders();
            }
        }

        private void StartRecorders()
        {
            if (_started) return;
            _started = true;
            _drawCallsRec = TryStart(ProfilerCategory.Render, "Draw Calls Count");
            _setPassRec = TryStart(ProfilerCategory.Render, "SetPass Calls Count");
            _batchesRec = TryStart(ProfilerCategory.Render, "Batches Count");
            _trianglesRec = TryStart(ProfilerCategory.Render, "Triangles Count");
            _verticesRec = TryStart(ProfilerCategory.Render, "Vertices Count");
            _mainThreadRec = TryStart(ProfilerCategory.Internal, "Main Thread");
            _gcAllocRec = TryStart(ProfilerCategory.Memory, "GC Allocated In Frame");
            _texMemRec = TryStart(ProfilerCategory.Memory, "Texture Memory");
            _meshMemRec = TryStart(ProfilerCategory.Memory, "Mesh Memory");
        }

        private void StopRecorders()
        {
            if (!_started) return;
            _started = false;
            DisposeRecorder(ref _drawCallsRec);
            DisposeRecorder(ref _setPassRec);
            DisposeRecorder(ref _batchesRec);
            DisposeRecorder(ref _trianglesRec);
            DisposeRecorder(ref _verticesRec);
            DisposeRecorder(ref _mainThreadRec);
            DisposeRecorder(ref _gcAllocRec);
            DisposeRecorder(ref _texMemRec);
            DisposeRecorder(ref _meshMemRec);
        }

        private static void DisposeRecorder(ref ProfilerRecorder rec)
        {
            if (rec.Valid) rec.Dispose();
            rec = default;
        }

        private static ProfilerRecorder TryStart(ProfilerCategory cat, string stat)
        {
            try { return ProfilerRecorder.StartNew(cat, stat); }
            catch { return default; }
        }

        public bool Tick(float unscaledDeltaTime)
        {
            _frameCounter++;
            _sampleElapsed += unscaledDeltaTime;
            if (_sampleElapsed < 0.25f) return false;

            Fps = _frameCounter / Mathf.Max(0.0001f, _sampleElapsed);
            FrameMs = (_sampleElapsed / Mathf.Max(1, _frameCounter)) * 1000f;

            if (Fps < FpsMin) FpsMin = Fps;
            if (Fps > FpsMax) FpsMax = Fps;
            _fpsSum += Fps;
            _fpsSamplesCount++;

            if (_detailedEnabled)
            {
                MonoUsedMb = Profiler.GetMonoUsedSizeLong() / (1024f * 1024f);
                MonoHeapMb = Profiler.GetMonoHeapSizeLong() / (1024f * 1024f);
                AllocatedMb = Profiler.GetTotalAllocatedMemoryLong() / (1024f * 1024f);
                ReservedMb = Profiler.GetTotalReservedMemoryLong() / (1024f * 1024f);

                DrawCalls = _drawCallsRec.Valid ? _drawCallsRec.LastValue : 0L;
                SetPassCalls = _setPassRec.Valid ? _setPassRec.LastValue : 0L;
                Batches = _batchesRec.Valid ? _batchesRec.LastValue : 0L;
                Triangles = _trianglesRec.Valid ? _trianglesRec.LastValue : 0L;
                Vertices = _verticesRec.Valid ? _verticesRec.LastValue : 0L;
                MainThreadMs = _mainThreadRec.Valid ? _mainThreadRec.LastValue * 1e-6f : FrameMs;
                GcAllocBytes = _gcAllocRec.Valid ? _gcAllocRec.LastValue : 0L;
                TextureMb = _texMemRec.Valid ? _texMemRec.LastValue / (1024f * 1024f) : 0f;
                MeshMb = _meshMemRec.Valid ? _meshMemRec.LastValue / (1024f * 1024f) : 0f;
                GcGen0 = GC.CollectionCount(0);
                GcGen1 = GC.CollectionCount(1);
                GcGen2 = GC.CollectionCount(2);

                if (!GraphPaused)
                {
                    bool isSpike = Fps < 30f || GcAllocBytes > 50 * 1024;
                    Push(FpsHistory, Mathf.Clamp(Fps, 1f, 240f));
                    Push(FrameMsHistory, Mathf.Clamp(FrameMs, 0.5f, 200f));
                    Push(MemoryMbHistory, AllocatedMb);
                    Push(DrawCallsHistory, DrawCalls);
                    PushBool(SpikeMarkers, isSpike);
                }

                Array.Copy(FpsHistory, _fpsSortScratch, HistoryLength);
                Array.Sort(_fpsSortScratch);
                FpsOnePercentLow = _fpsSortScratch[0];
            }

            _frameCounter = 0;
            _sampleElapsed = 0f;
            return true;
        }

        public void ResetMinMax()
        {
            FpsMin = Fps;
            FpsMax = Fps;
            _fpsSum = Fps;
            _fpsSamplesCount = 1;
        }

        public DebugMemoryBaseline CaptureBaseline()
        {
            Baseline = new DebugMemoryBaseline
            {
                Valid = true,
                CapturedAt = DateTime.Now.ToString("HH:mm:ss"),
                AllocatedMb = Profiler.GetTotalAllocatedMemoryLong() / (1024f * 1024f),
                MonoMb = Profiler.GetMonoUsedSizeLong() / (1024f * 1024f),
                TextureCount = Resources.FindObjectsOfTypeAll<Texture>().Length,
                MaterialCount = Resources.FindObjectsOfTypeAll<Material>().Length,
                MeshCount = Resources.FindObjectsOfTypeAll<Mesh>().Length,
                AudioClipCount = Resources.FindObjectsOfTypeAll<AudioClip>().Length,
                ActivePoolCount = CountActivePooled()
            };
            return Baseline;
        }

        public string FormatBaselineDelta()
        {
            if (!Baseline.Valid)
                return "No baseline captured. Tap 'Set Baseline', play 15s, then compare.";

            float curAlloc = Profiler.GetTotalAllocatedMemoryLong() / (1024f * 1024f);
            float curMono = Profiler.GetMonoUsedSizeLong() / (1024f * 1024f);
            int curTex = Resources.FindObjectsOfTypeAll<Texture>().Length;
            int curMat = Resources.FindObjectsOfTypeAll<Material>().Length;
            int curMesh = Resources.FindObjectsOfTypeAll<Mesh>().Length;
            int curAudio = Resources.FindObjectsOfTypeAll<AudioClip>().Length;
            int curPool = CountActivePooled();

            var sb = new StringBuilder(256);
            sb.AppendLine($"Baseline @ {Baseline.CapturedAt} → Now:");
            sb.AppendLine($"  Alloc RAM : {curAlloc:0.0}MB ({Signed(curAlloc - Baseline.AllocatedMb, "0.0")}MB)");
            sb.AppendLine($"  Mono Used : {curMono:0.0}MB ({Signed(curMono - Baseline.MonoMb, "0.0")}MB)");
            sb.AppendLine($"  Textures  : {curTex} ({SignedInt(curTex - Baseline.TextureCount)}) | Materials: {curMat} ({SignedInt(curMat - Baseline.MaterialCount)})");
            sb.AppendLine($"  Meshes    : {curMesh} ({SignedInt(curMesh - Baseline.MeshCount)}) | AudioClips: {curAudio} ({SignedInt(curAudio - Baseline.AudioClipCount)})");
            sb.AppendLine($"  Core.Pool : {curPool} active ({SignedInt(curPool - Baseline.ActivePoolCount)})");
            return sb.ToString();
        }

        public string FormatRenderTelemetry()
        {
            string tris = Triangles >= 1000 ? $"{Triangles / 1000f:0.0}K" : Triangles.ToString();
            string gc = GcAllocBytes >= 1024 ? $"{GcAllocBytes / 1024f:0.0}KB" : $"{GcAllocBytes}B";
            return $"DC:{DrawCalls} | Batch:{Batches} | SetP:{SetPassCalls} | Tris:{tris} | GC/f:{gc}";
        }

        public string FormatFullProfilerSummary()
        {
            var sb = new StringBuilder(384);
            string gcInfo = (GcGen0 == GcGen1 && GcGen1 == GcGen2)
                ? $"GC Runs: {GcGen0}"
                : $"GC Gen0/1/2: {GcGen0}/{GcGen1}/{GcGen2}";
            sb.AppendLine($"FPS: {Fps:0.0} (Min:{(FpsMin > 900 ? Fps : FpsMin):0} Avg:{FpsAvg:0} Max:{FpsMax:0} 1%Low:{FpsOnePercentLow:0})");
            sb.AppendLine($"Frame: {FrameMs:0.0}ms | MainThread: {MainThreadMs:0.0}ms");
            sb.AppendLine($"Render: {FormatRenderTelemetry()}");
            sb.AppendLine($"RAM: Alloc {AllocatedMb:0.0}MB / Res {ReservedMb:0.0}MB | Mono {MonoUsedMb:0.0}/{MonoHeapMb:0.0}MB");
            sb.AppendLine($"Assets: Tex {TextureMb:0.0}MB | Mesh {MeshMb:0.0}MB | {gcInfo}");
            return sb.ToString();
        }

        private static int CountActivePooled()
        {
            if (!Core.IsReady || !Core.TryGet<IPrefabPoolService>(out var pool)) return 0;
            var stats = pool.GetAllStats();
            int total = 0;
            for (int i = 0; i < stats.Count; i++) total += stats[i].ActiveCount;
            return total;
        }

        private static string Signed(float v, string fmt) => (v >= 0f ? "+" : "") + v.ToString(fmt);
        private static string SignedInt(int v) => (v >= 0 ? "+" : "") + v;

        private static void Push(float[] arr, float val)
        {
            for (int i = 1; i < arr.Length; i++) arr[i - 1] = arr[i];
            arr[arr.Length - 1] = val;
        }

        private static void PushBool(bool[] arr, bool val)
        {
            for (int i = 1; i < arr.Length; i++) arr[i - 1] = arr[i];
            arr[arr.Length - 1] = val;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DisposeRec(ref _drawCallsRec);
            DisposeRec(ref _setPassRec);
            DisposeRec(ref _batchesRec);
            DisposeRec(ref _trianglesRec);
            DisposeRec(ref _verticesRec);
            DisposeRec(ref _mainThreadRec);
            DisposeRec(ref _gcAllocRec);
            DisposeRec(ref _texMemRec);
            DisposeRec(ref _meshMemRec);
        }

        private static void DisposeRec(ref ProfilerRecorder r)
        {
            if (r.Valid) r.Dispose();
        }
    }
}
#endif

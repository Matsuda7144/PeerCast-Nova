using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PeerCast.Nova.Foundation.Logging;

using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

/// <summary>
/// Windows Media Foundation と waveOut を用いて MP3（大きな ID3v2 タグ付き含む）/ M4A / FLAC 等を
/// 非同期ストリーミング再生する通知音プレイヤー。
/// </summary>
internal static class WindowsMediaFoundationNotificationSoundPlayer
{
    private const uint MfApiVersion = 0x00020070u;
    private const uint MfSourceReaderAllStreams = 0xFFFFFFFEu;
    private const uint MfSourceReaderFirstAudioStream = 0xFFFFFFFDu;
    private const uint MfSourceReaderEndOfStream = 0x00000002u;
    private const uint WaveMapper = 0xFFFFFFFFu;
    private const uint CallbackEvent = 0x00050000u;
    private const uint WhdrDone = 0x00000001u;
    private const int SlotCount = 4;

    private static readonly Guid MfMtMajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MfMtSubtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MfMediaTypeAudio = new("73647561-0000-0010-8000-00aa00389b71");
    private static readonly Guid MfAudioFormatPcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly int HeaderSize = Marshal.SizeOf<WaveHeader>();
    private static readonly int FlagsOffset = Marshal.OffsetOf<WaveHeader>(nameof(WaveHeader.Flags)).ToInt32();

    private static readonly object SessionGate = new();
    private static ActiveSession? _currentSession;

    internal static bool TryStartPlayback(string fullPath, out string? diagnostic)
    {
        diagnostic = null;
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        Stop();

        using var initDone = new ManualResetEventSlim(false);
        var initSucceeded = false;
        string? initDiagnostic = null;
        var cts = new CancellationTokenSource();
        var waveEvent = new ManualResetEvent(false);
        var session = new ActiveSession(() =>
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                _ = waveEvent.Set();
            }
            catch (ObjectDisposedException)
            {
            }
        });

        lock (SessionGate)
        {
            _currentSession?.Cancel();
            _currentSession = session;
        }

        void CompleteInit(bool succeeded, string? error)
        {
            initSucceeded = succeeded;
            initDiagnostic = error;
            try
            {
                initDone.Set();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        var worker = new Thread(() =>
        {
            if (!OperatingSystem.IsWindows())
            {
                CompleteInit(false, "UnsupportedPlatform");
                waveEvent.Dispose();
                cts.Dispose();
                return;
            }

            var mfStarted = false;
            nint readerPtr = 0;
            IMFSourceReader? reader = null;
            nint waveOut = 0;
            var signaledInit = false;

            try
            {
                var hr = MFStartup(MfApiVersion, 0);
                if (hr < 0)
                {
                    CompleteInit(false, $"MFStartup=0x{hr:X8}");
                    signaledInit = true;
                    return;
                }

                mfStarted = true;
                hr = MFCreateSourceReaderFromURL(fullPath, 0, out readerPtr);
                if (hr < 0 || readerPtr == 0)
                {
                    CompleteInit(false, $"MFCreateSourceReaderFromURL=0x{hr:X8}");
                    signaledInit = true;
                    return;
                }

                reader = (IMFSourceReader)Marshal.GetObjectForIUnknown(readerPtr);
                _ = reader.SetStreamSelection(MfSourceReaderAllStreams, false);
                hr = reader.SetStreamSelection(MfSourceReaderFirstAudioStream, true);
                if (hr < 0)
                {
                    CompleteInit(false, $"SetStreamSelection=0x{hr:X8}");
                    signaledInit = true;
                    return;
                }

                hr = MFCreateMediaType(out var requestTypePtr);
                if (hr < 0 || requestTypePtr == 0)
                {
                    CompleteInit(false, $"MFCreateMediaType=0x{hr:X8}");
                    signaledInit = true;
                    return;
                }

                try
                {
                    var attrs = (IMFAttributes)Marshal.GetObjectForIUnknown(requestTypePtr);
                    try
                    {
                        var majorKey = MfMtMajorType;
                        var audioType = MfMediaTypeAudio;
                        var subKey = MfMtSubtype;
                        var pcmType = MfAudioFormatPcm;
                        _ = attrs.SetGUID(ref majorKey, ref audioType);
                        _ = attrs.SetGUID(ref subKey, ref pcmType);
                    }
                    finally
                    {
                        if (Marshal.IsComObject(attrs))
                        {
                            _ = Marshal.FinalReleaseComObject(attrs);
                        }
                    }

                    hr = reader.SetCurrentMediaType(MfSourceReaderFirstAudioStream, 0, requestTypePtr);
                    if (hr < 0)
                    {
                        CompleteInit(false, $"SetCurrentMediaType=0x{hr:X8}");
                        signaledInit = true;
                        return;
                    }
                }
                finally
                {
                    _ = Marshal.Release(requestTypePtr);
                }

                hr = reader.GetCurrentMediaType(MfSourceReaderFirstAudioStream, out var actualTypePtr);
                if (hr < 0 || actualTypePtr == 0)
                {
                    CompleteInit(false, $"GetCurrentMediaType=0x{hr:X8}");
                    signaledInit = true;
                    return;
                }

                nint wfPtr = 0;
                try
                {
                    hr = MFCreateWaveFormatExFromMFMediaType(actualTypePtr, out wfPtr, out _, 0);
                    if (hr < 0 || wfPtr == 0)
                    {
                        CompleteInit(false, $"MFCreateWaveFormatExFromMFMediaType=0x{hr:X8}");
                        signaledInit = true;
                        return;
                    }
                }
                finally
                {
                    _ = Marshal.Release(actualTypePtr);
                }

                uint openResult;
                try
                {
                    openResult = waveOutOpen(
                        out waveOut,
                        WaveMapper,
                        wfPtr,
                        waveEvent.SafeWaitHandle.DangerousGetHandle(),
                        0,
                        CallbackEvent);
                }
                finally
                {
                    CoTaskMemFree(wfPtr);
                }

                if (openResult != 0 || waveOut == 0)
                {
                    CompleteInit(false, $"waveOutOpen={openResult}");
                    signaledInit = true;
                    return;
                }

                CompleteInit(true, null);
                signaledInit = true;

                if (!cts.IsCancellationRequested)
                {
                    StreamLoop(session, reader, readerPtr, waveOut, waveEvent, cts);
                    // StreamLoop 内の finally がすべてのリソースを解放する。
                    reader = null;
                    readerPtr = 0;
                    waveOut = 0;
                    mfStarted = false;
                }
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Media Foundation notification sound playback failed.", exception);
                if (!signaledInit)
                {
                    CompleteInit(false, exception.GetType().Name);
                }
            }
            finally
            {
                lock (SessionGate)
                {
                    if (ReferenceEquals(_currentSession, session))
                    {
                        _currentSession = null;
                    }
                }

                if (mfStarted || reader is not null || readerPtr != 0 || waveOut != 0)
                {
                    CleanupPlaybackResources(waveOut, slots: null, reader, readerPtr, mfStarted, waveEvent, cts);
                }
            }
        })
        {
            IsBackground = true,
            Name = "PeerCastNova.MediaFoundationNotificationSound",
        };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();

        if (!initDone.Wait(TimeSpan.FromSeconds(5)))
        {
            session.Cancel();
            diagnostic = "InitializationTimeout";
            return false;
        }

        diagnostic = initDiagnostic;
        if (!initSucceeded)
        {
            lock (SessionGate)
            {
                if (ReferenceEquals(_currentSession, session))
                {
                    _currentSession = null;
                }
            }

            return false;
        }

        return true;
    }

    internal static void Stop()
    {
        ActiveSession? previous;
        lock (SessionGate)
        {
            previous = _currentSession;
            _currentSession = null;
        }

        previous?.Cancel();
    }

    private static void StreamLoop(
        ActiveSession session,
        IMFSourceReader reader,
        nint readerPtr,
        nint waveOut,
        ManualResetEvent waveEvent,
        CancellationTokenSource cts)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        var slots = new WaveSlot[SlotCount];
        try
        {
            var eof = false;
            var token = cts.Token;

            while (!token.IsCancellationRequested)
            {
                ReclaimCompletedSlots(waveOut, slots);

                if (eof)
                {
                    if (!slots.Any(static s => s.InUse))
                    {
                        break;
                    }

                    _ = waveEvent.WaitOne(50);
                    _ = waveEvent.Reset();
                    continue;
                }

                var freeIndex = Array.FindIndex(slots, static s => !s.InUse);
                if (freeIndex < 0)
                {
                    _ = waveEvent.WaitOne(50);
                    _ = waveEvent.Reset();
                    continue;
                }

                var hr = reader.ReadSample(
                    MfSourceReaderFirstAudioStream,
                    0,
                    out _,
                    out var flags,
                    out _,
                    out var samplePtr);
                if (hr < 0)
                {
                    break;
                }

                if ((flags & MfSourceReaderEndOfStream) != 0)
                {
                    eof = true;
                }

                if (samplePtr == 0)
                {
                    continue;
                }

                byte[]? pcm = null;
                var sample = (IMFSample)Marshal.GetObjectForIUnknown(samplePtr);
                try
                {
                    hr = sample.ConvertToContiguousBuffer(out var bufferPtr);
                    if (hr >= 0 && bufferPtr != 0)
                    {
                        var buffer = (IMFMediaBuffer)Marshal.GetObjectForIUnknown(bufferPtr);
                        try
                        {
                            if (buffer.Lock(out var rawPtr, out _, out var currentLength) >= 0 && currentLength > 0)
                            {
                                pcm = new byte[currentLength];
                                Marshal.Copy(rawPtr, pcm, 0, (int)currentLength);
                                _ = buffer.Unlock();
                            }
                        }
                        finally
                        {
                            if (Marshal.IsComObject(buffer))
                            {
                                _ = Marshal.FinalReleaseComObject(buffer);
                            }

                            _ = Marshal.Release(bufferPtr);
                        }
                    }
                }
                finally
                {
                    if (Marshal.IsComObject(sample))
                    {
                        _ = Marshal.FinalReleaseComObject(sample);
                    }

                    _ = Marshal.Release(samplePtr);
                }

                if (pcm is null || pcm.Length == 0 || token.IsCancellationRequested)
                {
                    continue;
                }

                if (!SubmitSlot(waveOut, ref slots[freeIndex], pcm))
                {
                    break;
                }
            }
        }
        finally
        {
            lock (SessionGate)
            {
                if (ReferenceEquals(_currentSession, session))
                {
                    _currentSession = null;
                }
            }

            CleanupPlaybackResources(waveOut, slots, reader, readerPtr, mfStarted: true, waveEvent, cts);
        }
    }

    private static bool SubmitSlot(nint waveOut, ref WaveSlot slot, byte[] pcm)
    {
        if (slot.HeaderPtr == 0)
        {
            slot.HeaderPtr = Marshal.AllocHGlobal(HeaderSize);
        }

        if (slot.Capacity < pcm.Length)
        {
            if (slot.DataPtr != 0)
            {
                Marshal.FreeHGlobal(slot.DataPtr);
            }

            slot.DataPtr = Marshal.AllocHGlobal(pcm.Length);
            slot.Capacity = pcm.Length;
        }

        Marshal.Copy(pcm, 0, slot.DataPtr, pcm.Length);
        var header = new WaveHeader
        {
            Data = slot.DataPtr,
            BufferLength = (uint)pcm.Length,
        };
        Marshal.StructureToPtr(header, slot.HeaderPtr, fDeleteOld: false);

        if (waveOutPrepareHeader(waveOut, slot.HeaderPtr, (uint)HeaderSize) != 0)
        {
            return false;
        }

        if (waveOutWrite(waveOut, slot.HeaderPtr, (uint)HeaderSize) != 0)
        {
            _ = waveOutUnprepareHeader(waveOut, slot.HeaderPtr, (uint)HeaderSize);
            return false;
        }

        slot.InUse = true;
        return true;
    }

    private static void ReclaimCompletedSlots(nint waveOut, WaveSlot[] slots)
    {
        for (var i = 0; i < slots.Length; i++)
        {
            if (!slots[i].InUse)
            {
                continue;
            }

            var flags = (uint)Marshal.ReadInt32(slots[i].HeaderPtr, FlagsOffset);
            if ((flags & WhdrDone) != 0)
            {
                _ = waveOutUnprepareHeader(waveOut, slots[i].HeaderPtr, (uint)HeaderSize);
                slots[i].InUse = false;
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void CleanupPlaybackResources(
        nint waveOut,
        WaveSlot[]? slots,
        IMFSourceReader? reader,
        nint readerPtr,
        bool mfStarted,
        ManualResetEvent? waveEvent,
        CancellationTokenSource? cts)
    {
        if (waveOut != 0)
        {
            _ = waveOutReset(waveOut);
            if (slots is not null)
            {
                for (var i = 0; i < slots.Length; i++)
                {
                    if (slots[i].InUse && slots[i].HeaderPtr != 0)
                    {
                        _ = waveOutUnprepareHeader(waveOut, slots[i].HeaderPtr, (uint)HeaderSize);
                        slots[i].InUse = false;
                    }
                }
            }

            _ = waveOutClose(waveOut);
        }

        if (slots is not null)
        {
            for (var i = 0; i < slots.Length; i++)
            {
                if (slots[i].HeaderPtr != 0)
                {
                    Marshal.FreeHGlobal(slots[i].HeaderPtr);
                    slots[i].HeaderPtr = 0;
                }

                if (slots[i].DataPtr != 0)
                {
                    Marshal.FreeHGlobal(slots[i].DataPtr);
                    slots[i].DataPtr = 0;
                }
            }
        }

        if (reader is not null && Marshal.IsComObject(reader))
        {
            _ = Marshal.FinalReleaseComObject(reader);
        }

        if (readerPtr != 0)
        {
            _ = Marshal.Release(readerPtr);
        }

        if (mfStarted)
        {
            _ = MFShutdown();
        }

        waveEvent?.Dispose();
        cts?.Dispose();
    }

    private sealed class ActiveSession(Action cancel)
    {
        public void Cancel() => cancel();
    }

    private struct WaveSlot
    {
        public nint HeaderPtr;
        public nint DataPtr;
        public int Capacity;
        public bool InUse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public nint Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public nuint User;
        public uint Flags;
        public uint Loops;
        public nint Next;
        public nuint Reserved;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3")]
    private interface IMFAttributes
    {
        void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7();
        void _8(); void _9(); void _10(); void _11(); void _12(); void _13(); void _14(); void _15();
        void _16(); void _17(); void _18(); void _19(); void _20();
        [PreserveSig]
        int SetGUID([In] ref Guid guidKey, [In] ref Guid guidValue);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4")]
    private interface IMFSample
    {
        void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7();
        void _8(); void _9(); void _10(); void _11(); void _12(); void _13(); void _14(); void _15();
        void _16(); void _17(); void _18(); void _19(); void _20(); void _21(); void _22(); void _23();
        void _24(); void _25(); void _26(); void _27(); void _28(); void _29();
        void _30(); void _31(); void _32(); void _33(); void _34(); void _35(); void _36(); void _37();
        [PreserveSig]
        int ConvertToContiguousBuffer(out nint ppBuffer);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("045fa593-8799-42b8-bc8d-8968c6453507")]
    private interface IMFMediaBuffer
    {
        [PreserveSig]
        int Lock(out nint ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
        [PreserveSig]
        int Unlock();
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993")]
    private interface IMFSourceReader
    {
        [PreserveSig]
        int GetStreamSelection(uint dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] out bool pfSelected);
        [PreserveSig]
        int SetStreamSelection(uint dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] bool fSelected);
        [PreserveSig]
        int GetNativeMediaType(uint dwStreamIndex, uint dwMediaTypeIndex, out nint ppMediaType);
        [PreserveSig]
        int GetCurrentMediaType(uint dwStreamIndex, out nint ppMediaType);
        [PreserveSig]
        int SetCurrentMediaType(uint dwStreamIndex, nint pdwReserved, nint pMediaType);
        [PreserveSig]
        int SetCurrentPosition([In] ref Guid guidTimeFormat, nint varPosition);
        [PreserveSig]
        int ReadSample(uint dwStreamIndex, uint dwControlFlags, out uint pdwActualStreamIndex, out uint pdwStreamFlags, out long pllTimestamp, out nint ppSample);
    }
}

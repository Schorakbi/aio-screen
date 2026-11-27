using System.Runtime.InteropServices;

namespace AioScreen.Video;

// Media Foundation (Windows' built-in video engine) through its Source Reader: opens a video file and
// hands back decoded frames as 32-bit RGB, already scaled down. Only the methods used are typed;
// the others are placeholders that keep the COM method order (vtable) correct and are never called.

[ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFAttributes
{
    void _GetItem(); void _GetItemType(); void _CompareItem(); void _Compare();
    [PreserveSig] int GetUINT32([In] ref Guid key, out uint value);
    [PreserveSig] int GetUINT64([In] ref Guid key, out ulong value);
    void _GetDouble(); void _GetGUID(); void _GetStringLength(); void _GetString(); void _GetAllocatedString();
    void _GetBlobSize(); void _GetBlob(); void _GetAllocatedBlob(); void _GetUnknown(); void _SetItem(); void _DeleteItem(); void _DeleteAllItems();
    [PreserveSig] int SetUINT32([In] ref Guid key, uint value);
    [PreserveSig] int SetUINT64([In] ref Guid key, ulong value);
    void _SetDouble();
    [PreserveSig] int SetGUID([In] ref Guid key, [In] ref Guid value);
    void _SetString(); void _SetBlob();
    [PreserveSig] int SetUnknown([In] ref Guid key, [MarshalAs(UnmanagedType.IUnknown)] object value);
    void _LockStore(); void _UnlockStore(); void _GetCount(); void _GetItemByIndex(); void _CopyAllItems();
}

// Lets Media Foundation use the graphics card (Direct3D 11) to decode and scale the video.
[ComImport, Guid("eb533d5d-2db6-40f8-97a9-494692014f07"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFDXGIDeviceManager
{
    void _CloseDeviceHandle(); void _GetVideoService(); void _LockDevice(); void _OpenDeviceHandle();
    [PreserveSig] int ResetDevice([MarshalAs(UnmanagedType.IUnknown)] object device, uint resetToken);
    void _TestDevice(); void _UnlockDevice();
}

[ComImport, Guid("9B7E4E00-342C-4106-A19F-4F2704F689F0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ID3D10Multithread
{
    void _Enter(); void _Leave();
    [PreserveSig] int SetMultithreadProtected([MarshalAs(UnmanagedType.Bool)] bool protect);
    void _GetMultithreadProtected();
}

/// <summary>PROPVARIANT holding a 64-bit integer (VT_I8), used to rewind.</summary>
[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PropVariantI8
{
    [FieldOffset(0)] public ushort VarType;
    [FieldOffset(8)] public long Value;
}

[ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaType
{
    // IMFAttributes (same order)
    void _GetItem(); void _GetItemType(); void _CompareItem(); void _Compare();
    [PreserveSig] int GetUINT32([In] ref Guid key, out uint value);
    [PreserveSig] int GetUINT64([In] ref Guid key, out ulong value);
    void _GetDouble(); void _GetGUID(); void _GetStringLength(); void _GetString(); void _GetAllocatedString();
    void _GetBlobSize(); void _GetBlob(); void _GetAllocatedBlob(); void _GetUnknown(); void _SetItem(); void _DeleteItem(); void _DeleteAllItems();
    [PreserveSig] int SetUINT32([In] ref Guid key, uint value);
    [PreserveSig] int SetUINT64([In] ref Guid key, ulong value);
    void _SetDouble();
    [PreserveSig] int SetGUID([In] ref Guid key, [In] ref Guid value);
    void _SetString(); void _SetBlob(); void _SetUnknown(); void _LockStore(); void _UnlockStore(); void _GetCount(); void _GetItemByIndex(); void _CopyAllItems();
    // IMFMediaType
    void _GetMajorType(); void _IsCompressedFormat(); void _IsEqual(); void _GetRepresentation(); void _FreeRepresentation();
}

[ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSample
{
    // IMFAttributes (30 methods, unused here)
    void _A01(); void _A02(); void _A03(); void _A04(); void _A05(); void _A06(); void _A07(); void _A08(); void _A09(); void _A10();
    void _A11(); void _A12(); void _A13(); void _A14(); void _A15(); void _A16(); void _A17(); void _A18(); void _A19(); void _A20();
    void _A21(); void _A22(); void _A23(); void _A24(); void _A25(); void _A26(); void _A27(); void _A28(); void _A29(); void _A30();
    // IMFSample
    void _GetSampleFlags(); void _SetSampleFlags(); void _GetSampleTime(); void _SetSampleTime(); void _GetSampleDuration(); void _SetSampleDuration();
    void _GetBufferCount(); void _GetBufferByIndex();
    [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
    void _AddBuffer(); void _RemoveBufferByIndex(); void _RemoveAllBuffers(); void _GetTotalLength(); void _CopyToBuffer();
}

[ComImport, Guid("045FA593-8799-42b8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaBuffer
{
    [PreserveSig] int Lock(out IntPtr buffer, out int maxLength, out int currentLength);
    [PreserveSig] int Unlock();
    void _GetCurrentLength(); void _SetCurrentLength(); void _GetMaxLength();
}

[ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSourceReader
{
    void _GetStreamSelection();
    [PreserveSig] int SetStreamSelection(uint streamIndex, [MarshalAs(UnmanagedType.Bool)] bool selected);
    [PreserveSig] int GetNativeMediaType(uint streamIndex, uint typeIndex, out IMFMediaType type);
    [PreserveSig] int GetCurrentMediaType(uint streamIndex, out IMFMediaType type);
    [PreserveSig] int SetCurrentMediaType(uint streamIndex, IntPtr reserved, IMFMediaType type);
    [PreserveSig] int SetCurrentPosition([In] ref Guid timeFormat, [In] ref PropVariantI8 position);
    [PreserveSig] int ReadSample(uint streamIndex, uint controlFlags, out uint actualStreamIndex, out uint streamFlags, out long timestamp, out IMFSample? sample);
    void _Flush(); void _GetServiceForStream(); void _GetPresentationAttribute();
}

internal static class Mf
{
    public const uint MF_VERSION = 0x00020070;
    public const uint FIRST_VIDEO_STREAM = 0xFFFFFFFC;
    public const uint ALL_STREAMS = 0xFFFFFFFE;
    public const uint READERF_ENDOFSTREAM = 0x2;
    public const uint READERF_CURRENTMEDIATYPECHANGED = 0x20;

    static readonly Guid MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    static readonly Guid MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    static readonly Guid MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    static readonly Guid MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    static readonly Guid MediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
    static readonly Guid VideoFormat_RGB32 = new("00000016-0000-0010-8000-00AA00389B71");
    static readonly Guid ADVANCED_VIDEO_PROCESSING = new("0f81da2c-b537-4672-a8b2-a681b17307a3");
    static readonly Guid BASIC_VIDEO_PROCESSING = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    static readonly Guid ENABLE_HARDWARE_TRANSFORMS = new("a634a91c-822b-41b9-a494-4de4643612b0");
    static readonly Guid SOURCE_READER_D3D_MANAGER = new("ec822da2-e1e9-4b29-a0d8-563c719f5269");

    [DllImport("d3d11.dll", ExactSpelling = true)]
    static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr featureLevels, uint featureLevelCount,
        uint sdkVersion, [MarshalAs(UnmanagedType.IUnknown)] out object device, out int featureLevel, IntPtr immediateContext);
    [DllImport("mfplat.dll", ExactSpelling = true)]
    static extern int MFCreateDXGIDeviceManager(out uint resetToken, out IMFDXGIDeviceManager manager);

    /// <summary>
    /// A Direct3D 11 device on the default graphics card, wrapped for Media Foundation, so videos are decoded by the
    /// card's video engine instead of the CPU. Null if the card or driver does not allow it.
    /// </summary>
    public static IMFDXGIDeviceManager? CreateGpuManager(out object? device)
    {
        device = null;
        try
        {
            const int D3D_DRIVER_TYPE_HARDWARE = 1;
            const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20, D3D11_CREATE_DEVICE_VIDEO_SUPPORT = 0x800;
            Check(D3D11CreateDevice(IntPtr.Zero, D3D_DRIVER_TYPE_HARDWARE, IntPtr.Zero, D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT,
                IntPtr.Zero, 0, 7, out device, out _, IntPtr.Zero));
            ((ID3D10Multithread)device).SetMultithreadProtected(true); // Media Foundation uses the device from several threads
            Check(MFCreateDXGIDeviceManager(out uint token, out var manager));
            Check(manager.ResetDevice(device, token));
            return manager;
        }
        catch (Exception e)
        {
            Log.Write("Video: graphics card decoding not available, using the CPU (" + e.Message + ")");
            if (device != null) Marshal.ReleaseComObject(device);
            device = null;
            return null;
        }
    }

    /// <summary>Back to the start of the video (for looping) without reopening the file.</summary>
    public static void Rewind(IMFSourceReader reader)
    {
        var timeFormat = Guid.Empty; // 100-nanosecond units
        var start = new PropVariantI8 { VarType = 20 /* VT_I8 */, Value = 0 };
        Check(reader.SetCurrentPosition(ref timeFormat, ref start));
    }

    [DllImport("mfplat.dll", ExactSpelling = true)] public static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll", ExactSpelling = true)] public static extern int MFShutdown();
    [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFCreateAttributes(out IMFAttributes attributes, uint initialSize);
    [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFCreateMediaType(out IMFMediaType type);
    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int MFCreateSourceReaderFromURL(string url, IMFAttributes? attributes, out IMFSourceReader reader);

    public static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    /// <summary>
    /// Opens a video for RGB32 frames. Tries to have Windows scale it so its short side is <paramref name="minSide"/>
    /// (less work per frame); falls back to the original size if that is not supported.
    /// </summary>
    public static IMFSourceReader Open(string path, int minSide, IMFDXGIDeviceManager? gpu, out int width, out int height, out int stride, out string mode)
    {
        if (gpu != null)
        {
            try
            {
                mode = "graphics card";
                return OpenWith(path, ADVANCED_VIDEO_PROCESSING, minSide, gpu, out width, out height, out stride);
            }
            catch (Exception e)
            {
                Log.Write("Video: graphics card decoding failed for this file, using the CPU (" + e.Message + ")");
            }
        }
        try
        {
            mode = "CPU, scaled";
            return OpenWith(path, ADVANCED_VIDEO_PROCESSING, minSide, null, out width, out height, out stride);
        }
        catch (Exception e)
        {
            Log.Write("Video: scaled decoding not available (" + e.Message + "); using the original size.");
            mode = "CPU, original size";
            return OpenWith(path, BASIC_VIDEO_PROCESSING, 0, null, out width, out height, out stride);
        }
    }

    static IMFSourceReader OpenWith(string path, Guid processing, int minSide, IMFDXGIDeviceManager? gpu, out int width, out int height, out int stride)
    {
        Check(MFCreateAttributes(out var attrs, 3));
        try
        {
            var key = processing;
            Check(attrs.SetUINT32(ref key, 1));
            if (gpu != null)
            {
                var hw = ENABLE_HARDWARE_TRANSFORMS;
                Check(attrs.SetUINT32(ref hw, 1));
                var mgr = SOURCE_READER_D3D_MANAGER;
                Check(attrs.SetUnknown(ref mgr, gpu));
            }
            Check(MFCreateSourceReaderFromURL(path, attrs, out var reader));
            try
            {
                Check(reader.SetStreamSelection(ALL_STREAMS, false));
                Check(reader.SetStreamSelection(FIRST_VIDEO_STREAM, true));

                int targetW = 0, targetH = 0;
                if (minSide > 0 && reader.GetNativeMediaType(FIRST_VIDEO_STREAM, 0, out var native) >= 0)
                {
                    try
                    {
                        var fs = MT_FRAME_SIZE;
                        if (native.GetUINT64(ref fs, out ulong size) >= 0)
                        {
                            int nw = (int)(size >> 32), nh = (int)(size & 0xFFFFFFFF);
                            double scale = nw > 0 && nh > 0 ? Math.Max((double)minSide / nw, (double)minSide / nh) : 1;
                            if (scale < 1)
                            {
                                targetW = (int)Math.Ceiling(nw * scale) & ~1;
                                targetH = (int)Math.Ceiling(nh * scale) & ~1;
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(native);
                    }
                }

                SetRgb32(reader, targetW, targetH);
                ReadFormat(reader, out width, out height, out stride);
                return reader;
            }
            catch
            {
                Marshal.ReleaseComObject(reader);
                throw;
            }
        }
        finally
        {
            Marshal.ReleaseComObject(attrs);
        }
    }

    static void SetRgb32(IMFSourceReader reader, int width, int height)
    {
        Check(MFCreateMediaType(out var type));
        try
        {
            var major = MT_MAJOR_TYPE; var video = MediaType_Video;
            Check(type.SetGUID(ref major, ref video));
            var sub = MT_SUBTYPE; var rgb = VideoFormat_RGB32;
            Check(type.SetGUID(ref sub, ref rgb));
            if (width > 0 && height > 0)
            {
                var fs = MT_FRAME_SIZE;
                Check(type.SetUINT64(ref fs, ((ulong)(uint)width << 32) | (uint)height));
            }
            Check(reader.SetCurrentMediaType(FIRST_VIDEO_STREAM, IntPtr.Zero, type));
        }
        finally
        {
            Marshal.ReleaseComObject(type);
        }
    }

    /// <summary>Size and row stride of the frames the reader currently produces (negative stride = bottom-up rows).</summary>
    public static void ReadFormat(IMFSourceReader reader, out int width, out int height, out int stride)
    {
        Check(reader.GetCurrentMediaType(FIRST_VIDEO_STREAM, out var current));
        try
        {
            var fs = MT_FRAME_SIZE;
            Check(current.GetUINT64(ref fs, out ulong size));
            width = (int)(size >> 32);
            height = (int)(size & 0xFFFFFFFF);
            var sk = MT_DEFAULT_STRIDE;
            stride = current.GetUINT32(ref sk, out uint s) >= 0 ? unchecked((int)s) : width * 4;
        }
        finally
        {
            Marshal.ReleaseComObject(current);
        }
    }
}

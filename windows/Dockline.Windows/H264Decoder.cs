using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Dockline;

/// <summary>Windows' own H.264 decoder (Media Foundation). Use from one thread at a time.</summary>
sealed class H264Decoder : IDisposable
{
    private static readonly Guid DecoderClass = new("62CE7E72-4C71-4d20-B15D-452831A87D9D");
    private static readonly Guid TransformInterface = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    private static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid clsid, IntPtr outer, int context, in Guid iid, out IntPtr instance);

    private readonly IMFTransform transform;
    private int codedWidth, codedHeight, width, height, stride;
    private long time;

    public H264Decoder()
    {
        MediaFactory.MFStartup(true).CheckError();
        Marshal.ThrowExceptionForHR(CoCreateInstance(DecoderClass, IntPtr.Zero, 1, TransformInterface, out var pointer));
        transform = new IMFTransform(pointer);
        using (var attributes = transform.Attributes) attributes.Set(LowLatency, 1u);
        using var input = MediaFactory.MFCreateMediaType();
        input.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        input.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264);
        transform.SetInputType(0, input, 0);
        ChooseOutput();
    }

    /// <summary>Feeds one access unit and returns the newest picture it produced, if any.</summary>
    public Bitmap? Decode(byte[] data, int offset)
    {
        var length = data.Length - offset;
        using var buffer = MediaFactory.MFCreateMemoryBuffer(length);
        buffer.Lock(out var pointer, out _, out _);
        Marshal.Copy(data, offset, pointer, length);
        buffer.Unlock();
        buffer.CurrentLength = length;
        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = time;
        sample.SampleDuration = 333_333;
        time += 333_333;
        transform.ProcessInput(0, sample, 0);
        return Drain();
    }

    private Bitmap? Drain()
    {
        Bitmap? latest = null;
        while (true)
        {
            var info = transform.GetOutputStreamInfo(0);
            using var buffer = MediaFactory.MFCreateMemoryBuffer(Math.Max(info.Size, 1));
            using var sample = MediaFactory.MFCreateSample();
            sample.AddBuffer(buffer);
            var output = new OutputDataBuffer { StreamID = 0, Sample = sample };
            var result = transform.ProcessOutput(ProcessOutputFlags.None, 1, ref output, out _);
            output.Events?.Dispose();
            if (result.Code == ResultCode.TransformNeedMoreInput.Code) return latest;
            if (result.Code == ResultCode.TransformStreamChange.Code) { ChooseOutput(); continue; }
            result.CheckError();
            latest?.Dispose();
            latest = ToBitmap(buffer);
        }
    }

    private void ChooseOutput()
    {
        for (var i = 0; ; i++)
        {
            using var type = transform.GetOutputAvailableType(0, i);
            if (type.GetGUID(MediaTypeAttributeKeys.Subtype) != VideoFormatGuids.NV12) continue;
            transform.SetOutputType(0, type, 0);
            var size = type.GetUInt64(MediaTypeAttributeKeys.FrameSize);
            codedWidth = width = (int)(size >> 32);
            codedHeight = height = (int)(uint)size;
            stride = type.GetUInt32(MediaTypeAttributeKeys.DefaultStride, out var s).Success ? (int)s : codedWidth;
            // The visible part, when the coded size is padded: MFVideoArea ends with its width and height.
            var area = new byte[16];
            if (type.GetBlob(MediaTypeAttributeKeys.MinimumDisplayAperture, area).Success)
            {
                width = BitConverter.ToInt32(area, 8);
                height = BitConverter.ToInt32(area, 12);
            }
            return;
        }
    }

    private unsafe Bitmap ToBitmap(IMFMediaBuffer buffer)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        var target = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        buffer.Lock(out var source, out _, out _);
        var luma = (byte*)source;
        var chroma = luma + stride * codedHeight;
        int w = width, pitch = stride;
        var rows = (byte*)target.Scan0;
        var targetStride = target.Stride;
        Parallel.For(0, height, y =>
        {
            var from = luma + y * pitch;
            var uv = chroma + y / 2 * pitch;
            var to = (int*)(rows + y * targetStride);
            for (var x = 0; x < w; x++)
            {
                var c = 298 * (from[x] - 16) + 128;
                var u = uv[x & ~1] - 128;
                var v = uv[x | 1] - 128;
                var r = Math.Clamp((c + 409 * v) >> 8, 0, 255);
                var g = Math.Clamp((c - 100 * u - 208 * v) >> 8, 0, 255);
                var b = Math.Clamp((c + 516 * u) >> 8, 0, 255);
                to[x] = unchecked((int)0xFF000000) | r << 16 | g << 8 | b;
            }
        });
        buffer.Unlock();
        bitmap.UnlockBits(target);
        return bitmap;
    }

    public void Dispose() => transform.Dispose();
}

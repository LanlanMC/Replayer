using System;
using System.Collections.Generic;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace osu.Game.Rulesets.Replayer.Encoder.Mft
{
    public sealed class D3D11ColorConverter : IDisposable
    {
        public const int BUFFER_COUNT = 4;
        private const int max_input_views = 8;

        private readonly ID3D11Device device;
        private readonly ID3D11DeviceContext context;
        private readonly uint width;
        private readonly uint height;
        private readonly int fps;

        private ID3D11VideoDevice? videoDevice;
        private ID3D11VideoContext? videoContext;
        private ID3D11VideoProcessorEnumerator? enumerator;
        private ID3D11VideoProcessor? processor;
        private readonly ID3D11Texture2D[] nv12Textures = new ID3D11Texture2D[BUFFER_COUNT];
        private readonly ID3D11VideoProcessorOutputView[] outputViews = new ID3D11VideoProcessorOutputView[BUFFER_COUNT];
        private readonly List<(WeakReference<ID3D11Texture2D> Tex, IntPtr Ptr, ID3D11VideoProcessorInputView View)> inputViews = new(max_input_views);
        private readonly VideoProcessorStream[] streams = new VideoProcessorStream[1];

        public ID3D11Texture2D GetNV12Texture(int slot)
        {
            int index = Math.Abs(slot) % BUFFER_COUNT;
            return nv12Textures[index] ?? throw new InvalidOperationException($"NV12 texture slot {index} not initialized.");
        }

        public D3D11ColorConverter(ID3D11Device device, ID3D11DeviceContext context, uint width, uint height, int fps = 60)
        {
            this.device = device;
            this.context = context;
            this.width = width;
            this.height = height;
            this.fps = fps > 0 ? fps : 60;

            initVideoProcessor();
        }

        private void initVideoProcessor()
        {
            try
            {
                videoDevice = device.QueryInterface<ID3D11VideoDevice>();
                videoContext = context.QueryInterface<ID3D11VideoContext>();

                int safeFps = fps > 0 ? fps : 60;
                var contentDesc = new VideoProcessorContentDescription
                {
                    InputFrameFormat = VideoFrameFormat.Progressive,
                    InputFrameRate = new Rational(safeFps, 1),
                    InputWidth = (int)width,
                    InputHeight = (int)height,
                    OutputFrameRate = new Rational(safeFps, 1),
                    OutputWidth = (int)width,
                    OutputHeight = (int)height,
                    Usage = VideoUsage.PlaybackNormal
                };

                enumerator = videoDevice.CreateVideoProcessorEnumerator(contentDesc);
                processor = videoDevice.CreateVideoProcessor(enumerator, 0);

                // Match D3D11 BGRA -> NV12 conversion to BT.709 limited (TV) range so colors align with tagged output metadata.
                using (var videoContext1 = videoContext.QueryInterfaceOrNull<ID3D11VideoContext1>())
                {
                    if (videoContext1 != null)
                    {
                        videoContext1.VideoProcessorSetStreamColorSpace1(processor, 0, ColorSpaceType.RgbFullG22NoneP709);
                        videoContext1.VideoProcessorSetOutputColorSpace1(processor, ColorSpaceType.YcbcrStudioG22LeftP709);
                    }
                }

                var texDesc = new Texture2DDescription
                {
                    Width = (int)width,
                    Height = (int)height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.NV12,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                    CPUAccessFlags = CpuAccessFlags.None,
                    MiscFlags = ResourceOptionFlags.None
                };

                var outputViewDesc = new VideoProcessorOutputViewDescription
                {
                    ViewDimension = VideoProcessorOutputViewDimension.Texture2D
                };

                for (int i = 0; i < BUFFER_COUNT; i++)
                {
                    nv12Textures[i] = device.CreateTexture2D(texDesc);
                    outputViews[i] = videoDevice.CreateVideoProcessorOutputView(nv12Textures[i], enumerator, outputViewDesc);
                }
            }
            catch (Exception ex)
            {
                try { Dispose(); }
                catch { }

                throw new NotSupportedException($"Failed to initialize D3D11 Video Processor for color conversion: {ex.Message}", ex);
            }
        }

        public void Convert(ID3D11Texture2D sourceTexture, int slot = 0)
        {
            if (videoContext == null || processor == null || videoDevice == null || enumerator == null)
                throw new InvalidOperationException("Video processor is not initialized.");

            int index = Math.Abs(slot) % BUFFER_COUNT;
            var outputView = outputViews[index];

            if (outputView == null)
                throw new InvalidOperationException($"Output view at slot {index} is not initialized.");

            IntPtr key = sourceTexture.NativePointer;
            ID3D11VideoProcessorInputView? inputView = null;

            for (int i = inputViews.Count - 1; i >= 0; i--)
            {
                var entry = inputViews[i];

                if (!entry.Tex.TryGetTarget(out var target) || target.NativePointer == IntPtr.Zero)
                {
                    entry.View.Dispose();
                    inputViews.RemoveAt(i);
                    continue;
                }

                if (ReferenceEquals(target, sourceTexture) && entry.Ptr == key)
                {
                    inputView = entry.View;

                    if (i != inputViews.Count - 1)
                    {
                        inputViews.RemoveAt(i);
                        inputViews.Add(entry);
                    }

                    break;
                }

                if (entry.Ptr == key)
                {
                    // NativePointer address was reused by a different texture instance
                    entry.View.Dispose();
                    inputViews.RemoveAt(i);
                }
            }

            if (inputView == null)
            {
                if (inputViews.Count >= max_input_views)
                {
                    inputViews[0].View.Dispose();
                    inputViews.RemoveAt(0);
                }

                var inputViewDesc = new VideoProcessorInputViewDescription
                {
                    ViewDimension = VideoProcessorInputViewDimension.Texture2D,
                    Texture2D = new Texture2DVideoProcessorInputView { MipSlice = 0 }
                };
                inputView = videoDevice.CreateVideoProcessorInputView(sourceTexture, enumerator, inputViewDesc);
                inputViews.Add((new WeakReference<ID3D11Texture2D>(sourceTexture), key, inputView));
            }

            streams[0] = new VideoProcessorStream
            {
                Enable = true,
                OutputIndex = 0,
                InputFrameOrField = 0,
                PastFrames = 0,
                FutureFrames = 0,
                InputSurface = inputView
            };

            videoContext.VideoProcessorBlt(processor, outputView, 0, streams.Length, streams);
        }

        public void Dispose()
        {
            foreach (var entry in inputViews)
                entry.View.Dispose();
            inputViews.Clear();

            for (int i = 0; i < BUFFER_COUNT; i++)
            {
                outputViews[i]?.Dispose();
                outputViews[i] = null!;
                nv12Textures[i]?.Dispose();
                nv12Textures[i] = null!;
            }

            processor?.Dispose();
            processor = null;
            enumerator?.Dispose();
            enumerator = null;
            videoContext?.Dispose();
            videoContext = null;
            videoDevice?.Dispose();
            videoDevice = null;
        }
    }
}

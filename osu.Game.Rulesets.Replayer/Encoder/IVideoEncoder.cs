using System;
using Vortice.Direct3D11;

namespace osu.Game.Rulesets.Replayer.Encoder
{
    /// <summary>
    /// Common abstraction for hardware video encoders accepting Direct3D 11 textures.
    /// </summary>
    public interface IVideoEncoder : IDisposable
    {
        /// <summary>
        /// Callback invoked whenever an encoded NALU packet or slice is ready.
        /// </summary>
        Action<ReadOnlySpan<byte>, long, bool>? OnPacketEncoded { get; set; }

        /// <summary>
        /// Encodes a Direct3D 11 texture frame into the video stream.
        /// </summary>
        /// <param name="texture">Source D3D11 texture containing the rendered frame.</param>
        /// <param name="frameIndex">Sequential frame index (used for presentation timestamps).</param>
        void EncodeFrame(ID3D11Texture2D texture, long frameIndex);

        /// <summary>
        /// Flushes any pending frames buffered inside the encoder.
        /// </summary>
        void Flush();
    }
}

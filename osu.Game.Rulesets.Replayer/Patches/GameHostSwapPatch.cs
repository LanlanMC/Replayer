using System;
using System.Threading;
using osu.Framework.Platform;

namespace osu.Game.Rulesets.Replayer.Patches
{
    /// <summary>
    /// Harmony prefix patch hooking <see cref="GameHost.Swap"/> for offline video frame interception.
    /// <para>
    /// <b>Execution Timing:</b> In osu.Framework's main render loop (<c>GameHost.DrawFrame</c>), this hook executes
    /// immediately after all draw calls are finalized (<c>Renderer.FinishFrame()</c>) and right before the back buffer
    /// is flipped or presented to the screen (<c>Renderer.SwapBuffers()</c>).
    /// </para>
    /// <para>
    /// <b>Purpose:</b> Enables zero-copy GPU DMA frame capture (Direct3D 11 <c>CopyResource</c>) directly into NVENC
    /// hardware video encoding surfaces without CPU round-trips or PCIe memory overhead.
    /// </para>
    /// <para>
    /// <b>Important Note:</b> This patch intercepts swapchain buffer flipping (<see cref="GameHost.Swap"/>); it does
    /// <b>NOT</b> replace or substitute the <see cref="GameHost"/> instance itself.
    /// </para>
    /// </summary>
    public static class GameHostSwapPatch
    {
        /// <summary>
        /// Synchronization root guarding access to <see cref="OnBeforeSwap"/> callback registration and invocation.
        /// </summary>
        public static readonly object SwapLock = new object();

        private static Action<GameHost>? onBeforeSwap;
        private static volatile bool isExecuting;

        /// <summary>
        /// Delegate invoked synchronously before <see cref="GameHost.Swap"/> completes presentation.
        /// Receives the active <see cref="GameHost"/> instance for graphics device access.
        /// </summary>
        public static Action<GameHost>? OnBeforeSwap
        {
            get => Volatile.Read(ref onBeforeSwap);
            set
            {
                lock (SwapLock)
                    Volatile.Write(ref onBeforeSwap, value);
            }
        }

        /// <summary>
        /// Indicates whether the <see cref="OnBeforeSwap"/> callback is currently being executed.
        /// </summary>
        public static bool IsExecuting => isExecuting;

        /// <summary>
        /// Clears the registered <see cref="OnBeforeSwap"/> callback safely within <see cref="SwapLock"/>,
        /// ensuring any in-flight <see cref="Prefix"/> execution has completed before returning.
        /// </summary>
        public static void ResetAndWait()
        {
            lock (SwapLock)
            {
                Volatile.Write(ref onBeforeSwap, null);
            }
        }

        /// <summary>
        /// Harmony prefix hook executed before <see cref="GameHost.Swap"/>.
        /// Invokes <see cref="OnBeforeSwap"/> if registered.
        /// </summary>
        /// <param name="__instance">The active <see cref="GameHost"/> instance.</param>
        public static void Prefix(GameHost __instance)
        {
            if (Volatile.Read(ref onBeforeSwap) == null)
                return;

            lock (SwapLock)
            {
                var action = onBeforeSwap;
                if (action == null)
                    return;

                isExecuting = true;

                try
                {
                    action(__instance);
                }
                finally
                {
                    isExecuting = false;
                }
            }
        }
    }
}

// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using osu.Framework.Graphics.Containers;
using osu.Framework.Input.Bindings;
using osu.Framework.Input.Events;
using osu.Game.Input.Bindings;
using osuTK;
using osuTK.Input;

namespace osu.Game.Rulesets.Replayer.Rendering
{
    public partial class RenderInputBlocker : Container, IKeyBindingHandler<GlobalAction>
    {
        private readonly Action onAbortRequested;
        private readonly Func<bool>? canImmediateExit;

        private DateTime? holdStartTime;
        private bool isHolding;
        private bool actionFired;
        private const double required_hold_seconds = 1.0;

        public RenderInputBlocker(Action onAbortRequested, Func<bool>? canImmediateExit = null)
        {
            this.onAbortRequested = onAbortRequested;
            this.canImmediateExit = canImmediateExit;
        }

        public void BeginHold()
        {
            if (actionFired || isHolding)
                return;

            if (canImmediateExit?.Invoke() == true)
            {
                actionFired = true;
                onAbortRequested?.Invoke();
                return;
            }

            isHolding = true;
            holdStartTime = DateTime.UtcNow;
        }

        public void CancelHold()
        {
            if (!isHolding)
                return;

            isHolding = false;
            holdStartTime = null;
        }

        public override bool ReceivePositionalInputAt(Vector2 screenSpacePos) => true;

        public override bool AcceptsFocus => true;
        public override bool ChangeFocusOnClick => true;

        protected override void LoadComplete()
        {
            base.LoadComplete();
            GetContainingFocusManager()?.ChangeFocus(this);
        }

        protected override void OnFocusLost(FocusLostEvent e)
        {
            base.OnFocusLost(e);
            CancelHold();
            Schedule(() => GetContainingFocusManager()?.ChangeFocus(this));
        }

        protected override void Update()
        {
            base.Update();

            if (isHolding && !actionFired)
            {
                var keyboard = GetContainingInputManager()?.CurrentState.Keyboard;

                if (keyboard != null && !keyboard.Keys.IsPressed(Key.Escape))
                {
                    CancelHold();
                    return;
                }

                if (holdStartTime != null)
                {
                    double elapsed = (DateTime.UtcNow - holdStartTime.Value).TotalSeconds;

                    if (elapsed >= required_hold_seconds)
                    {
                        actionFired = true;
                        CancelHold();
                        onAbortRequested?.Invoke();
                    }
                }
            }
        }

        protected override bool OnHover(HoverEvent e) => true;
        protected override bool OnMouseMove(MouseMoveEvent e) => true;
        protected override bool OnMouseDown(MouseDownEvent e) => true;
        protected override void OnMouseUp(MouseUpEvent e) { }
        protected override bool OnClick(ClickEvent e) => true;
        protected override bool OnDoubleClick(DoubleClickEvent e) => true;
        protected override bool OnScroll(ScrollEvent e) => true;
        protected override bool OnDragStart(DragStartEvent e) => true;
        protected override void OnDrag(DragEvent e) { }
        protected override void OnDragEnd(DragEndEvent e) { }

        protected override bool OnTouchDown(TouchDownEvent e) => true;
        protected override void OnTouchMove(TouchMoveEvent e) { }
        protected override void OnTouchUp(TouchUpEvent e) { }

        protected override bool OnKeyDown(KeyDownEvent e)
        {
            if (e.Key == Key.Escape && !e.Repeat)
            {
                BeginHold();
                return true;
            }

            return true;
        }

        protected override void OnKeyUp(KeyUpEvent e)
        {
            if (e.Key == Key.Escape)
            {
                CancelHold();
            }

            base.OnKeyUp(e);
        }

        protected override bool OnJoystickPress(JoystickPressEvent e) => true;
        protected override void OnJoystickRelease(JoystickReleaseEvent e) { }
        protected override bool OnMidiDown(MidiDownEvent e) => true;
        protected override void OnMidiUp(MidiUpEvent e) { }

        public bool OnPressed(KeyBindingPressEvent<GlobalAction> e)
        {
            if (e.Action == GlobalAction.Back || e.Action == GlobalAction.QuickExit)
            {
                BeginHold();
                return true;
            }

            return true;
        }

        public void OnReleased(KeyBindingReleaseEvent<GlobalAction> e)
        {
            if (e.Action == GlobalAction.Back || e.Action == GlobalAction.QuickExit)
            {
                CancelHold();
            }
        }
    }
}

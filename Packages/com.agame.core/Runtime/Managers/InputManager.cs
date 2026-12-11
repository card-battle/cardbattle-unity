using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.EnhancedTouch;
using UnityEngine.InputSystem.Utilities;
using ETouch = UnityEngine.InputSystem.EnhancedTouch.Touch;

namespace AGame.Core
{
    public enum SwipeDirection
    {
        None,
        Up,
        Down,
        Left,
        Right
    }

    /// <summary>Snapshot of a two-finger pinch, delivered each frame while pinching.</summary>
    public readonly struct PinchGesture
    {
        /// <summary>Screen-space point halfway between the two fingers (good pivot for zoom).</summary>
        public readonly Vector2 Midpoint;

        /// <summary>Current distance in pixels between the two fingers.</summary>
        public readonly float Distance;

        /// <summary>Change in that distance since last frame, in pixels. Positive = fingers spreading (zoom in).</summary>
        public readonly float Delta;

        /// <summary>Distance / previous distance. &gt;1 = spreading (zoom in), &lt;1 = pinching (zoom out).</summary>
        public readonly float ScaleFactor;

        public PinchGesture(Vector2 midpoint, float distance, float delta, float scaleFactor)
        {
            Midpoint = midpoint;
            Distance = distance;
            Delta = delta;
            ScaleFactor = scaleFactor;
        }
    }

    /// <summary>
    ///     Single-pointer input built on the new Input System's <see cref="Pointer" />, which unifies
    ///     mouse (Editor/standalone), touch (mobile) and pen behind one API — so the same code drives
    ///     taps, drags and swipes everywhere.
    ///
    ///     Subscribe to the events rather than polling from many places, so UI-blocking and gesture
    ///     thresholds are decided once, here. Place one instance in your boot scene (it's a persistent
    ///     <see cref="SingletonMono{T}" />).
    /// </summary>
    public class InputManager : SingletonMono<InputManager>
    {
        #region Config

        [Header("Gesture thresholds (screen pixels / seconds, unscaled)")]
        [Tooltip("Max press duration and movement still counted as a tap (vs a hold/drag).")]
        [SerializeField]
        private float _tapMaxDuration = 0.3f;

        [SerializeField] private float _tapMaxMovement = 20f;

        [Tooltip("Movement from the press point before a press is treated as a drag.")]
        [SerializeField]
        private float _dragThreshold = 10f;

        [Tooltip("A press released within this time and past this distance fires a swipe.")]
        [SerializeField]
        private float _swipeMinDistance = 75f;

        [SerializeField] private float _swipeMaxDuration = 0.5f;

        [Tooltip("Master switch: ignore presses that start over blocking UI. " +
                 "Which UI counts as blocking is defined by UI Blocking Layers below.")]
        [SerializeField]
        private bool _ignoreWhenOverUI = true;

        [Tooltip("Only UI whose GameObject is on one of these layers blocks gameplay touches. " +
                 "Put interactive UI (buttons, HUD) on a layer included here, and non-interactive " +
                 "overlays on a layer that's excluded so touches pass through. Defaults to Everything.")]
        [SerializeField]
        private LayerMask _uiBlockingLayers = ~0;

        [Tooltip("While two or more fingers are down, cancel the single-pointer tap/drag/swipe " +
                 "events so a pinch doesn't also pan/select via the primary finger.")]
        [SerializeField]
        private bool _suppressPointerDuringMultiTouch = true;

        #endregion

        #region Events

        /// <summary>Pointer pressed down (screen position). Not fired if the press started over UI and blocking is on.</summary>
        public event Action<Vector2> PointerDown;

        /// <summary>Pointer released (screen position).</summary>
        public event Action<Vector2> PointerUp;

        /// <summary>A quick press+release that didn't move much — a click/tap (screen position).</summary>
        public event Action<Vector2> Tapped;

        /// <summary>Drag started (position where the press began), once movement passes the threshold.</summary>
        public event Action<Vector2> DragBegan;

        /// <summary>Fired each frame while dragging (current screen position). See <see cref="DragDelta" /> for the per-frame move.</summary>
        public event Action<Vector2> Dragging;

        /// <summary>Drag ended (screen position at release).</summary>
        public event Action<Vector2> DragEnded;

        /// <summary>A fast directional flick (up/down/left/right).</summary>
        public event Action<SwipeDirection> Swiped;

        #endregion

        #region State

        /// <summary>Latest pointer position in screen pixels.</summary>
        public Vector2 PointerPosition { get; private set; }

        /// <summary>How far the pointer moved since last frame (only meaningful while pressed).</summary>
        public Vector2 DragDelta { get; private set; }

        /// <summary>True between press and release.</summary>
        public bool IsPressed { get; private set; }

        /// <summary>True once the current press has moved far enough to count as a drag.</summary>
        public bool IsDragging { get; private set; }

        /// <summary>Turn input processing on/off (e.g. during cutscenes or loading).</summary>
        public bool InputEnabled { get; set; } = true;

        private Vector2 _pressStartPos;
        private float _pressStartTime;
        private Vector2 _lastPos;

        // True when the current press began over UI and is being ignored end-to-end.
        private bool _pressBlocked;

        #endregion

        #region Unity loop

        private void Update()
        {
            if (!InputEnabled) return;

            var pointer = Pointer.current;
            if (pointer == null) return; // no mouse/touch device present

            var pos = pointer.position.ReadValue();
            PointerPosition = pos;

            // A pinch/multi-touch drives the primary Pointer too; optionally abandon the
            // single-pointer gesture so it doesn't pan/select underneath the pinch.
            if (_suppressPointerDuringMultiTouch && ActiveTouchCount >= 2)
            {
                CancelPress();
            }
            else if (pointer.press.wasPressedThisFrame) OnPressBegan(pos);
            else if (pointer.press.wasReleasedThisFrame) OnPressEnded(pos);
            else if (IsPressed) OnPressHeld(pos);

            ProcessPinch();
        }

        #endregion

        #region Processing

        private void OnPressBegan(Vector2 pos)
        {
            // Decide UI-blocking once, at press time, and honor it for the whole gesture.
            _pressBlocked = _ignoreWhenOverUI && IsPointerOverBlockingUI(pos);
            if (_pressBlocked) return;

            IsPressed = true;
            IsDragging = false;
            _pressStartPos = pos;
            _lastPos = pos;
            _pressStartTime = Time.unscaledTime;
            DragDelta = Vector2.zero;

            PointerDown?.Invoke(pos);
        }

        private void OnPressHeld(Vector2 pos)
        {
            DragDelta = pos - _lastPos;
            _lastPos = pos;

            if (!IsDragging && (pos - _pressStartPos).sqrMagnitude >= _dragThreshold * _dragThreshold)
            {
                IsDragging = true;
                DragBegan?.Invoke(_pressStartPos);
            }

            if (IsDragging) Dragging?.Invoke(pos);
        }

        private void OnPressEnded(Vector2 pos)
        {
            if (_pressBlocked)
            {
                _pressBlocked = false;
                return;
            }

            if (!IsPressed) return;

            IsPressed = false;
            PointerPosition = pos;
            PointerUp?.Invoke(pos);

            var travel = pos - _pressStartPos;
            var duration = Time.unscaledTime - _pressStartTime;

            if (IsDragging)
                DragEnded?.Invoke(pos);
            else if (duration <= _tapMaxDuration && travel.magnitude <= _tapMaxMovement)
                Tapped?.Invoke(pos);

            // A swipe can accompany a drag end — fire it independently so listeners can pick either.
            if (duration <= _swipeMaxDuration && travel.magnitude >= _swipeMinDistance)
                Swiped?.Invoke(ToSwipeDirection(travel));

            IsDragging = false;
            DragDelta = Vector2.zero;
        }

        // Abandons an in-progress press without firing tap/swipe (used when a pinch takes over).
        // A drag in progress is ended so listeners (e.g. a camera pan) stop cleanly, and the
        // eventual release of this same press is swallowed via _pressBlocked.
        private void CancelPress()
        {
            if (!IsPressed) return;

            if (IsDragging) DragEnded?.Invoke(PointerPosition);

            IsPressed = false;
            IsDragging = false;
            DragDelta = Vector2.zero;
            _pressBlocked = true;
        }

        #endregion

        #region Helpers

        // Reused across calls so RaycastAll doesn't allocate a fresh list each press.
        private static readonly List<RaycastResult> UiRaycastResults = new();

        // True if any UI under screenPos sits on a layer included in _uiBlockingLayers.
        private bool IsPointerOverBlockingUI(Vector2 screenPos)
        {
            if (EventSystem.current == null) return false;

            var eventData = new PointerEventData(EventSystem.current) { position = screenPos };
            UiRaycastResults.Clear();
            EventSystem.current.RaycastAll(eventData, UiRaycastResults);

            foreach (var result in UiRaycastResults)
                if ((_uiBlockingLayers.value & (1 << result.gameObject.layer)) != 0)
                    return true;

            return false;
        }

        private static SwipeDirection ToSwipeDirection(Vector2 delta)
        {
            if (Mathf.Abs(delta.x) >= Mathf.Abs(delta.y))
                return delta.x >= 0 ? SwipeDirection.Right : SwipeDirection.Left;

            return delta.y >= 0 ? SwipeDirection.Up : SwipeDirection.Down;
        }

        #endregion

        #region Multi-touch

        // Multi-touch uses the Input System's EnhancedTouch API, which must be enabled before
        // Touch.activeTouches / onFinger* callbacks report anything. Enabled here for the primary
        // instance only (duplicates are destroyed by SingletonMono before this runs).

        /// <summary>Raised when a finger first touches the screen.</summary>
        public event Action<Finger> FingerDown;

        /// <summary>Raised when a touching finger moves.</summary>
        public event Action<Finger> FingerMove;

        /// <summary>Raised when a finger leaves the screen.</summary>
        public event Action<Finger> FingerUp;

        /// <summary>Two fingers touched down — a pinch began (arg is the midpoint).</summary>
        public event Action<Vector2> PinchBegan;

        /// <summary>Fired each frame while two fingers are down and their distance changes.</summary>
        public event Action<PinchGesture> Pinching;

        /// <summary>A pinch ended (a finger lifted so fewer than two remain).</summary>
        public event Action PinchEnded;

        /// <summary>Number of fingers currently on the screen.</summary>
        public int ActiveTouchCount => EnhancedTouchSupport.enabled ? ETouch.activeTouches.Count : 0;

        /// <summary>All fingers currently on the screen. Empty when enhanced touch isn't enabled.</summary>
        public ReadOnlyArray<ETouch> ActiveTouches =>
            EnhancedTouchSupport.enabled ? ETouch.activeTouches : new ReadOnlyArray<ETouch>();

        private bool _touchInitialized;
        private bool _isPinching;
        private float _pinchPrevDistance;

        // Finger indices whose press started over blocking UI; suppressed for the whole touch
        // (finger events + pinch) so UI-blocking works the same as the single-pointer path.
        private readonly HashSet<int> _blockedFingers = new();

        protected override void Awake()
        {
            base.Awake();
            if (Instance != this) return; // only the surviving singleton wires up global touch

            _touchInitialized = true;
            EnhancedTouchSupport.Enable();
            ETouch.onFingerDown += OnFingerDown;
            ETouch.onFingerMove += OnFingerMove;
            ETouch.onFingerUp += OnFingerUp;
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            if (!_touchInitialized) return; // never wired up (was a destroyed duplicate)

            _touchInitialized = false;
            ETouch.onFingerDown -= OnFingerDown;
            ETouch.onFingerMove -= OnFingerMove;
            ETouch.onFingerUp -= OnFingerUp;
            if (EnhancedTouchSupport.enabled) EnhancedTouchSupport.Disable();
        }

        // The Finger callbacks fire even while InputEnabled is off; gate them so multi-touch
        // honors the same on/off switch as the single-pointer path.
        private void OnFingerDown(Finger finger)
        {
            if (!InputEnabled) return;

            // Decide UI-blocking once, at touch-down, and remember it for this finger.
            if (_ignoreWhenOverUI && IsPointerOverBlockingUI(finger.screenPosition))
            {
                _blockedFingers.Add(finger.index);
                return;
            }

            FingerDown?.Invoke(finger);
        }

        private void OnFingerMove(Finger finger)
        {
            if (!InputEnabled || _blockedFingers.Contains(finger.index)) return;
            FingerMove?.Invoke(finger);
        }

        private void OnFingerUp(Finger finger)
        {
            // Always clear the blocked flag on release (even if input is disabled) so the index
            // is free for the next touch that reuses it.
            var wasBlocked = _blockedFingers.Remove(finger.index);
            if (!InputEnabled || wasBlocked) return;

            FingerUp?.Invoke(finger);
        }

        // Polled from Update: tracks the two-finger distance and emits pinch begin/change/end.
        private void ProcessPinch()
        {
            // Use the first two touches whose fingers aren't UI-blocked, so a pinch can't start
            // (or keep going) from a finger that landed on UI.
            var a = Vector2.zero;
            var b = Vector2.zero;
            var found = 0;

            foreach (var touch in ActiveTouches)
            {
                if (_blockedFingers.Contains(touch.finger.index)) continue;

                if (found == 0) a = touch.screenPosition;
                else b = touch.screenPosition;

                if (++found == 2) break;
            }

            if (found < 2)
            {
                if (_isPinching)
                {
                    _isPinching = false;
                    PinchEnded?.Invoke();
                }

                return;
            }

            var distance = Vector2.Distance(a, b);
            var midpoint = (a + b) * 0.5f;

            if (!_isPinching)
            {
                _isPinching = true;
                _pinchPrevDistance = distance;
                PinchBegan?.Invoke(midpoint);
                return;
            }

            var delta = distance - _pinchPrevDistance;
            var scale = _pinchPrevDistance > Mathf.Epsilon ? distance / _pinchPrevDistance : 1f;
            _pinchPrevDistance = distance;

            if (!Mathf.Approximately(delta, 0f))
                Pinching?.Invoke(new PinchGesture(midpoint, distance, delta, scale));
        }

        #endregion
    }
}

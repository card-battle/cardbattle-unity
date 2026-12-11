using System;
using System.Collections.Generic;

namespace AGame.Core
{
    /// <summary>
    ///     Lightweight pub/sub event system supporting 0-3 parameter callbacks.
    ///     Backed by a single Dictionary&lt;string, Delegate&gt; instead of one dictionary per arity,
    ///     since Action, Action&lt;A&gt;, Action&lt;A,B&gt;, Action&lt;A,B,C&gt; all derive from Delegate.
    ///     Each event name is bound to exactly one signature: registering a different signature
    ///     under an already-used name is rejected with an error instead of silently coexisting.
    /// </summary>
    public class MessageSystem
    {
        private static readonly Dictionary<string, Delegate> _events = new();

        private static void AddListener(string eventName, Delegate listener)
        {
            if (_events.TryGetValue(eventName, out var existing))
            {
                if (existing.GetType() != listener.GetType())
                {
                    GameLog.LogError($"[MessageSystem] \"{eventName}\" is already registered with signature " +
                                     $"{existing.GetType()}, cannot add a {listener.GetType()} listener.");
                    return;
                }

                _events[eventName] = Delegate.Combine(existing, listener);
            }
            else
            {
                _events[eventName] = listener;
            }
        }

        private static void RemoveListener(string eventName, Delegate listener)
        {
            if (!_events.TryGetValue(eventName, out var existing)) return;

            var result = Delegate.Remove(existing, listener);
            if (result == null)
                _events.Remove(eventName);
            else
                _events[eventName] = result;
        }

        private static T Resolve<T>(string eventName) where T : Delegate
        {
            if (!_events.TryGetValue(eventName, out var del)) return null;

            if (del is T typed) return typed;

            GameLog.LogWarning($"[MessageSystem] \"{eventName}\" was triggered with signature {typeof(T)} " +
                               $"but is registered as {del.GetType()}.");
            return null;
        }

        public static void StartListening(string eventName, Action listener)
        {
            AddListener(eventName, listener);
        }

        public static void StopListening(string eventName, Action listener)
        {
            RemoveListener(eventName, listener);
        }

        public static void TriggerEvent(string eventName)
        {
            Resolve<Action>(eventName)?.Invoke();
        }

        #region one param

        public static void StartListening<A>(string eventName, Action<A> listener)
        {
            AddListener(eventName, listener);
        }

        public static void StopListening<A>(string eventName, Action<A> listener)
        {
            RemoveListener(eventName, listener);
        }

        public static void TriggerEvent<A>(string eventName, A param)
        {
            Resolve<Action<A>>(eventName)?.Invoke(param);
        }

        #endregion one param

        #region two param

        public static void StartListening<A, B>(string eventName, Action<A, B> listener)
        {
            AddListener(eventName, listener);
        }

        public static void StopListening<A, B>(string eventName, Action<A, B> listener)
        {
            RemoveListener(eventName, listener);
        }

        public static void TriggerEvent<A, B>(string eventName, A param1, B param2)
        {
            Resolve<Action<A, B>>(eventName)?.Invoke(param1, param2);
        }

        #endregion two param

        #region three param

        public static void StartListening<A, B, C>(string eventName, Action<A, B, C> listener)
        {
            AddListener(eventName, listener);
        }

        public static void StopListening<A, B, C>(string eventName, Action<A, B, C> listener)
        {
            RemoveListener(eventName, listener);
        }

        public static void TriggerEvent<A, B, C>(string eventName, A param1, B param2, C param3)
        {
            Resolve<Action<A, B, C>>(eventName)?.Invoke(param1, param2, param3);
        }

        #endregion three param
    }
}

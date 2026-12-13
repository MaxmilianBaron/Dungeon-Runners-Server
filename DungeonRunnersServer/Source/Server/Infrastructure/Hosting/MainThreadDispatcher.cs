using System;
using System.Collections.Concurrent;
using DungeonRunners.Engine;

namespace DungeonRunners.Core
{
    public class MainThreadDispatcher : MonoBehaviour
    {
        private static MainThreadDispatcher _instance;
        private static readonly ConcurrentQueue<Action> _executionQueue = new();

        public static MainThreadDispatcher Instance
        {
            get
            {
                if (_instance == null)
                {
                    var go = new GameObject("MainThreadDispatcher");
                    _instance = go.AddComponent<MainThreadDispatcher>();
                    DontDestroyOnLoad(go);
                }
                return _instance;
            }
        }

        void Awake()
        {
            if (_instance == null)
            {
                _instance = this;
                DontDestroyOnLoad(gameObject);
            }
            else if (_instance != this)
            {
                Destroy(gameObject);
            }
        }

        void Update()
        {
            // A callback may enqueue more work or wait on a producer. Never call it under a queue lock.
            while (_executionQueue.TryDequeue(out var callback))
            {
                try { callback(); }
                catch (Exception ex)
                {
                    Debug.LogError($"[MAIN-THREAD-DISPATCHER] state=failed message='{ex}'");
                }
            }
        }

        public static void Enqueue(Action action)
        {
            if (action == null) return;

            _executionQueue.Enqueue(action);
        }

    }
}

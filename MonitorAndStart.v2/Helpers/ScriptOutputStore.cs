using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace MonitorAndStart.v2.Helpers
{
    // Simple in-memory store to keep last N lines per job id
    public static class ScriptOutputStore
    {
        private static readonly ConcurrentDictionary<int, FixedSizeQueue<string>> _store = new();
        private const int MaxLines = 200;
        // Event raised when a new line is added: (jobId, line)
        public static event System.Action<int, string>? LineAdded;

        public static void AddLine(int jobId, string line)
        {
            var q = _store.GetOrAdd(jobId, _ => new FixedSizeQueue<string>(MaxLines));
            q.Enqueue(line);
            try { LineAdded?.Invoke(jobId, line); } catch { }
        }

        public static IList<string> GetLines(int jobId)
        {
            if (_store.TryGetValue(jobId, out var q))
                return q.ToList();
            return new List<string>();
        }

        private class FixedSizeQueue<T>
        {
            private readonly int _max;
            private readonly LinkedList<T> _list = new();

            public FixedSizeQueue(int max)
            {
                _max = max;
            }

            public void Enqueue(T item)
            {
                lock (_list)
                {
                    _list.AddLast(item);
                    while (_list.Count > _max)
                        _list.RemoveFirst();
                }
            }

            public List<T> ToList()
            {
                lock (_list)
                {
                    return new List<T>(_list);
                }
            }
        }
    }
}

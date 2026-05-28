namespace WinCCAlarmViewer
{
    /// <summary>
    /// COM Worker 线程池，管理多个 ComWorker 实例进行并行 WinCC 变量读写
    /// </summary>
    public class ComWorkerPool : IDisposable
    {
        private readonly ComWorker[] _workers;
        private readonly int _workerCount;
        private volatile bool _isConnected;
        private bool _disposed;

        public bool IsConnected => _isConnected;
        public int ActiveWorkerCount => _workers.Count(w => !w.IsFaulted);

        public event EventHandler<string>? StatusChanged;
        public event EventHandler<string>? ErrorOccurred;

        public ComWorkerPool(int workerCount)
        {
            _workerCount = Math.Max(1, workerCount);
            _workers = new ComWorker[_workerCount];
            for (int i = 0; i < _workerCount; i++)
            {
                _workers[i] = new ComWorker(i);
            }
        }

        public bool Connect()
        {
            if (_isConnected) return true;

            // 串行连接：逐个 Worker 连接，避免多个 COM 实例同时创建导致崩溃
            int successCount = 0;
            foreach (var worker in _workers)
            {
                worker.RequestConnect();
                worker.WaitCompletion(15000);
                if (!worker.IsFaulted) successCount++;
                else break; // 第一个失败就不再继续
            }

            if (successCount == 0)
            {
                try { ErrorOccurred?.Invoke(this, "所有 Worker 初始化 COM 失败，请确认 WinCC Runtime 已运行"); } catch { }
                return false;
            }

            _isConnected = true;
            if (successCount < _workerCount)
                try { StatusChanged?.Invoke(this, $"已连接 WinCC Runtime（{successCount}/{_workerCount} 个 Worker 可用）"); } catch { }
            else
                try { StatusChanged?.Invoke(this, $"已连接 WinCC Runtime（{successCount} 个并行 Worker）"); } catch { }

            return true;
        }

        public void Disconnect()
        {
            foreach (var worker in _workers)
                worker.RequestDisconnect();
            foreach (var worker in _workers)
                worker.WaitCompletion(5000);
            _isConnected = false;
            try { StatusChanged?.Invoke(this, "已断开 WinCC 连接"); } catch { }
        }

        public Dictionary<string, object?> ReadAllParallel(List<string> tagNames)
        {
            if (!_isConnected || tagNames.Count == 0)
                return new Dictionary<string, object?>();

            var activeWorkers = _workers.Where(w => !w.IsFaulted).ToArray();
            if (activeWorkers.Length == 0)
            {
                _isConnected = false;
                return new Dictionary<string, object?>();
            }

            var partitions = PartitionList(tagNames, activeWorkers.Length);
            for (int i = 0; i < activeWorkers.Length; i++)
            {
                activeWorkers[i].RequestRead(partitions[i]);
            }
            foreach (var worker in activeWorkers)
            {
                worker.WaitCompletion(120000);
            }

            var results = new Dictionary<string, object?>(tagNames.Count);
            foreach (var worker in activeWorkers)
            {
                foreach (var result in worker.Results)
                    results[result.Key] = result.Value;
            }

            foreach (var worker in activeWorkers)
            {
                if (worker.IsFaulted)
                    try { ErrorOccurred?.Invoke(this, $"Worker {worker.WorkerId} 在读取过程中出错"); } catch { }
            }

            return results;
        }

        public bool WriteTag(string tagName, object value)
        {
            if (!_isConnected) return false;

            var worker = _workers.FirstOrDefault(w => !w.IsFaulted);
            if (worker == null) return false;

            worker.RequestWrite(tagName, value);
            worker.WaitCompletion(10000);
            return worker.WriteSuccess;
        }

        public bool CheckConnection()
        {
            if (!_isConnected) return false;

            var worker = _workers.FirstOrDefault(w => !w.IsFaulted);
            if (worker == null)
            {
                _isConnected = false;
                return false;
            }

            worker.RequestCheckConnection();
            worker.WaitCompletion(5000);
            if (!worker.ConnectionValid)
            {
                _isConnected = false;
                return false;
            }
            return true;
        }

        private static List<List<string>> PartitionList(List<string> source, int partitionCount)
        {
            int capacityPerPartition = (source.Count / partitionCount) + 1;
            var partitions = new List<List<string>>(partitionCount);
            for (int i = 0; i < partitionCount; i++)
                partitions.Add(new List<string>(capacityPerPartition));
            for (int j = 0; j < source.Count; j++)
                partitions[j % partitionCount].Add(source[j]);
            return partitions;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                Disconnect();
                foreach (var worker in _workers)
                    worker.Dispose();
            }
        }
    }
}

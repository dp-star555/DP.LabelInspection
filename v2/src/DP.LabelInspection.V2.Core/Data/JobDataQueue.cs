using System;
using System.Collections.Generic;

namespace DP.LabelInspection.V2.Data;

/// <summary>
/// 下发数据队列：打印机前置下发、检测按顺序消费（FIFO）。
/// 过期数据在取出时被跳过并记录，防止串料；线程安全。
/// </summary>
public sealed class JobDataQueue
{
    private readonly object _gate = new();
    private readonly LinkedList<JobData> _items = new();

    public int Capacity { get; set; } = 1000;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _items.Count;
            }
        }
    }

    public void Enqueue(JobData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        lock (_gate)
        {
            foreach (JobData existing in _items)
            {
                if (existing.JobId == data.JobId)
                {
                    throw new InvalidOperationException($"JobId 重复下发: {data.JobId}");
                }
            }

            if (_items.Count >= Capacity)
            {
                throw new InvalidOperationException($"下发队列已满（{Capacity}），检测端可能停滞");
            }

            _items.AddLast(data);
        }
    }

    /// <summary>取出下一条未过期数据；expired 返回被跳过的过期项。</summary>
    public JobData? TryDequeue(DateTimeOffset now, out List<JobData> expired)
    {
        expired = new List<JobData>();
        lock (_gate)
        {
            while (_items.First != null)
            {
                JobData head = _items.First.Value;
                _items.RemoveFirst();
                if (head.IsExpired(now))
                {
                    expired.Add(head);
                    continue;
                }

                return head;
            }

            return null;
        }
    }

    /// <summary>按 JobId 精确取出（相机触发携带 JobId 时使用，优先于 FIFO）。</summary>
    public JobData? TryTake(string jobId)
    {
        lock (_gate)
        {
            for (LinkedListNode<JobData>? n = _items.First; n != null; n = n.Next)
            {
                if (n.Value.JobId == jobId)
                {
                    _items.Remove(n);
                    return n.Value;
                }
            }

            return null;
        }
    }

    public IReadOnlyList<JobData> Snapshot()
    {
        lock (_gate)
        {
            return new List<JobData>(_items);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
        }
    }
}

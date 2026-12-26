using System.Security.Cryptography;
using System.Text;
using GameEngine.Abstractions;

namespace GameEngine.Runtime;

/// <summary>
/// Ограниченная очередь описателей команд с дедупликацией.
/// <para>
/// Идемпотентность обеспечивает окно недавних ключей: ключи хранятся в порядке
/// появления, их не больше <c>MaxSize * 4</c>. При переполнении вытесняется
/// самый старый ключ, поэтому команда, ключ которой был вытеснен, будет принята
/// повторно. Это осознанный контракт: очередь защищает от дублей в пределах
/// окна, а не от повторов за всё время работы, иначе память росла бы без
/// ограничения (находка №19 в docs/solid-review.md).
/// </para>
/// </summary>
public sealed class CommandQueue
{
    /// <summary>Во сколько раз окно дедупликации больше вместимости очереди.</summary>
    private const int KnownKeysCapacityFactor = 4;

    private readonly object _sync = new();
    private readonly Queue<CommandEnvelope> _queue = new();
    private readonly HashSet<string> _knownKeys = new(StringComparer.Ordinal);

    /// <summary>Порядок появления ключей для FIFO-вытеснения.</summary>
    private readonly Queue<string> _knownKeyOrder = new();

    private readonly int _maxSize;
    private readonly int _knownKeysCapacity;
    private long _nextSequence;

    public CommandQueue(int maxSize = 1024)
    {
        if (maxSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxSize), "Queue size must be positive.");
        }

        _maxSize = maxSize;
        _knownKeysCapacity = maxSize * KnownKeysCapacityFactor;
    }

    public int MaxSize => _maxSize;

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _queue.Count;
            }
        }
    }

    public long LastEnqueuedSequence
    {
        get
        {
            lock (_sync)
            {
                return _nextSequence;
            }
        }
    }

    public EnqueueResult Enqueue(
        string scopeId,
        string commandKey,
        IReadOnlyDictionary<string, object?> arguments,
        string? idempotencyKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(commandKey);
        ArgumentNullException.ThrowIfNull(arguments);

        var key = string.IsNullOrWhiteSpace(idempotencyKey)
            ? ComputeIdempotencyKey(scopeId, commandKey, arguments)
            : idempotencyKey;

        lock (_sync)
        {
            if (_knownKeys.Contains(key))
            {
                return EnqueueResult.Rejected(
                    EnqueueStatus.RejectedDuplicate,
                    $"Command with idempotency key '{key}' was already accepted.");
            }

            if (_queue.Count >= _maxSize)
            {
                return EnqueueResult.Rejected(
                    EnqueueStatus.RejectedQueueFull,
                    $"Command queue is full ({_maxSize}).");
            }

            var sequence = ++_nextSequence;
            var envelope = new CommandEnvelope(sequence, scopeId, commandKey, arguments, key);
            _queue.Enqueue(envelope);
            RememberKey(key);
            return EnqueueResult.Ok(envelope);
        }
    }

    public bool TryDequeue(out CommandEnvelope envelope)
    {
        lock (_sync)
        {
            return _queue.TryDequeue(out envelope!);
        }
    }

    public IReadOnlyList<CommandEnvelope> Snapshot()
    {
        lock (_sync)
        {
            return _queue.ToArray();
        }
    }

    public IReadOnlyCollection<string> KnownIdempotencyKeys
    {
        get
        {
            lock (_sync)
            {
                return _knownKeys.ToArray();
            }
        }
    }

    /// <summary>
    /// Заменяет очередь восстановленными envelope-ами, сохраняя sequence.
    /// <paramref name="minimumSequence"/> — уже обработанный sequence мира:
    /// новые команды обязаны продолжить нумерацию после него.
    /// </summary>
    public void Restore(
        IEnumerable<CommandEnvelope> envelopes,
        long minimumSequence = 0,
        IEnumerable<string>? knownIdempotencyKeys = null)
    {
        ArgumentNullException.ThrowIfNull(envelopes);
        var ordered = envelopes.OrderBy(envelope => envelope.Sequence).ToArray();

        if (ordered.Length > _maxSize)
        {
            throw new InvalidOperationException(
                $"Snapshot queue has {ordered.Length} commands, but max size is {_maxSize}.");
        }

        if (ordered.Any(envelope => envelope.Sequence <= minimumSequence))
        {
            throw new InvalidOperationException(
                $"Snapshot queue contains a command with sequence <= {minimumSequence}.");
        }

        lock (_sync)
        {
            _queue.Clear();
            _knownKeys.Clear();
            _knownKeyOrder.Clear();
            _nextSequence = Math.Max(0, minimumSequence);

            if (knownIdempotencyKeys is not null)
            {
                foreach (var key in knownIdempotencyKeys)
                {
                    RememberKey(key);
                }
            }

            var pendingKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var envelope in ordered)
            {
                if (!pendingKeys.Add(envelope.IdempotencyKey))
                {
                    throw new InvalidOperationException(
                        $"Snapshot queue contains duplicate idempotency key '{envelope.IdempotencyKey}'.");
                }

                RememberKey(envelope.IdempotencyKey);
                _queue.Enqueue(envelope);
                _nextSequence = Math.Max(_nextSequence, envelope.Sequence);
            }
        }
    }

    /// <summary>
    /// Возвращает очередь к снимку, снятому до начала транзакции: pending-команды,
    /// окно дедупликации и <see cref="LastEnqueuedSequence"/>. В отличие от
    /// <see cref="Restore"/> не проверяет sequence против мира и не требует
    /// «новых» номеров: транзакционный откат обязан воспроизвести прежнее
    /// состояние очереди, включая уже извлечённые из неё команды.
    /// Вызывается <see cref="WorldTransactionCommand"/> при откате.
    /// </summary>
    internal void RestoreSnapshot(
        IReadOnlyList<CommandEnvelope> pending,
        long lastEnqueuedSequence,
        IEnumerable<string>? knownIdempotencyKeys = null)
    {
        ArgumentNullException.ThrowIfNull(pending);
        var ordered = pending.OrderBy(envelope => envelope.Sequence).ToArray();

        if (ordered.Length > _maxSize)
        {
            throw new InvalidOperationException(
                $"Transaction snapshot has {ordered.Length} commands, but max size is {_maxSize}.");
        }

        lock (_sync)
        {
            _queue.Clear();
            _knownKeys.Clear();
            _knownKeyOrder.Clear();

            if (knownIdempotencyKeys is not null)
            {
                foreach (var key in knownIdempotencyKeys)
                {
                    RememberKey(key);
                }
            }

            foreach (var envelope in ordered)
            {
                RememberKey(envelope.IdempotencyKey);
                _queue.Enqueue(envelope);
            }

            _nextSequence = ordered.Length == 0
                ? Math.Max(0, lastEnqueuedSequence)
                : Math.Max(lastEnqueuedSequence, ordered[^1].Sequence);
        }
    }

    /// <summary>
    /// Запоминает ключ в окне дедупликации и вытесняет самые старые ключи,
    /// когда окно переполнено. Вызывается под <c>_sync</c>.
    /// </summary>
    private void RememberKey(string key)
    {
        if (_knownKeys.Add(key))
        {
            _knownKeyOrder.Enqueue(key);
        }

        while (_knownKeys.Count > _knownKeysCapacity &&
               _knownKeyOrder.TryDequeue(out var oldest))
        {
            _knownKeys.Remove(oldest);
        }
    }

    /// <summary>
    /// Канонический idempotency key: <c>SHA256(scopeId|commandKey|canonicalJson)</c>
    /// в hex. Каноническая запись аргументов (<see cref="CanonicalJson"/>) не
    /// зависит от порядка ключей словарей и от культуры потока.
    /// </summary>
    private static string ComputeIdempotencyKey(
        string scopeId,
        string commandKey,
        IReadOnlyDictionary<string, object?> arguments)
    {
        var json = CanonicalJson.Write(arguments);
        var bytes = Encoding.UTF8.GetBytes($"{scopeId}|{commandKey}|{json}");
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}

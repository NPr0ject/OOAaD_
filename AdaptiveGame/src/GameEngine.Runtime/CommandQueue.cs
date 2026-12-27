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
        Require.That(
            maxSize > 0,
            () => new ArgumentOutOfRangeException(nameof(maxSize), "Queue size must be positive."));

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

        // Явный ключ приоритетнее вычисленного: Where оставляет только
        // непустые кандидаты, а DefaultIfEmpty вычисляет ключ по аргументам
        // лениво — только когда явного ключа нет.
        var key = new[] { idempotencyKey }
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate))
            .DefaultIfEmpty()
            .Single() ?? ComputeIdempotencyKey(scopeId, commandKey, arguments);

        lock (_sync)
        {
            return DuplicateRejections[_knownKeys.Contains(key)](key)
                ?? CapacityRejections[_queue.Count >= _maxSize](this)
                ?? Accept(scopeId, commandKey, arguments, key);
        }
    }

    /// <summary>Дубликат ключа — отказ в приёме, ключи не расходуются.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string, EnqueueResult?>> DuplicateRejections =
        new Dictionary<bool, Func<string, EnqueueResult?>>
        {
            [true] = key => EnqueueResult.Rejected(
                EnqueueStatus.RejectedDuplicate,
                $"Command with idempotency key '{key}' was already accepted."),
            [false] = _ => null,
        };

    /// <summary>Переполненная очередь — отказ в приёме.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<CommandQueue, EnqueueResult?>> CapacityRejections =
        new Dictionary<bool, Func<CommandQueue, EnqueueResult?>>
        {
            [true] = queue => EnqueueResult.Rejected(
                EnqueueStatus.RejectedQueueFull,
                $"Command queue is full ({queue._maxSize})."),
            [false] = _ => null,
        };

    private EnqueueResult Accept(
        string scopeId,
        string commandKey,
        IReadOnlyDictionary<string, object?> arguments,
        string key)
    {
        var sequence = ++_nextSequence;
        var envelope = new CommandEnvelope(sequence, scopeId, commandKey, arguments, key);
        _queue.Enqueue(envelope);
        RememberKey(key);
        return EnqueueResult.Ok(envelope);
    }

    public bool TryDequeue(out CommandEnvelope envelope)
    {
        lock (_sync)
        {
            return _queue.TryDequeue(out envelope!);
        }
    }

    /// <summary>
    /// Освобождает ключ идемпотентности после извлечения команды на исполнение.
    /// Окно дедупликации защищает от накопления <b>ожидающих</b> команд: пока
    /// команда в очереди, повтор с тем же ключом отклоняется. Периодический
    /// источник (авто-тик, см. <see cref="GameSession.EnableAutoTick"/>) после
    /// исполнения обязан иметь возможность поставить следующий тик, поэтому
    /// маркер авто-тика освобождает свой ключ; для прикладных команд окно
    /// работает как прежде.
    /// </summary>
    internal void ReleaseKey(string idempotencyKey)
    {
        lock (_sync)
        {
            _knownKeys.Remove(idempotencyKey);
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
        var ordered = OrderAndCheckCapacity(envelopes, "Snapshot queue");

        Require.That(
            ordered.All(envelope => envelope.Sequence > minimumSequence),
            () => new InvalidOperationException(
                $"Snapshot queue contains a command with sequence <= {minimumSequence}."));

        lock (_sync)
        {
            ClearPendingAndKeys();
            _nextSequence = Math.Max(0, minimumSequence);
            RestoreKnownKeys(knownIdempotencyKeys);

            var pendingKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var envelope in ordered)
            {
                Require.That(
                    pendingKeys.Add(envelope.IdempotencyKey),
                    () => new InvalidOperationException(
                        $"Snapshot queue contains duplicate idempotency key '{envelope.IdempotencyKey}'."));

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
        var ordered = OrderAndCheckCapacity(pending, "Transaction snapshot");

        lock (_sync)
        {
            ClearPendingAndKeys();
            RestoreKnownKeys(knownIdempotencyKeys);

            foreach (var envelope in ordered)
            {
                RememberKey(envelope.IdempotencyKey);
                _queue.Enqueue(envelope);
            }

            // Пустой восстановленный список: нумерация продолжается с последнего
            // sequence мира; Max по DefaultIfEmpty даёт то же значение.
            _nextSequence = Math.Max(
                lastEnqueuedSequence,
                ordered.Select(envelope => envelope.Sequence).DefaultIfEmpty(0).Max());
        }
    }

    private CommandEnvelope[] OrderAndCheckCapacity(IEnumerable<CommandEnvelope> commands, string source)
    {
        var ordered = commands.OrderBy(envelope => envelope.Sequence).ToArray();
        Require.That(
            ordered.Length <= _maxSize,
            () => new InvalidOperationException(
                $"{source} has {ordered.Length} commands, but max size is {_maxSize}."));
        return ordered;
    }

    // Caller holds the queue lock.
    private void ClearPendingAndKeys()
    {
        _queue.Clear();
        _knownKeys.Clear();
        _knownKeyOrder.Clear();
    }

    private void RestoreKnownKeys(IEnumerable<string>? keys)
    {
        foreach (var key in keys ?? Enumerable.Empty<string>())
        {
            RememberKey(key);
        }
    }

    /// <summary>
    /// Запоминает ключ в окне дедупликации и вытесняет самые старые ключи,
    /// когда окно переполнено. Вызывается под <c>_sync</c>.
    /// </summary>
    private void RememberKey(string key)
    {
        // Порядок появления ключей ведётся только для новых ключей.
        var added = _knownKeys.Add(key);
        RememberNewKey[added](this, key);

        while (_knownKeys.Count > _knownKeysCapacity &&
               _knownKeyOrder.TryDequeue(out var oldest))
        {
            _knownKeys.Remove(oldest);
        }
    }

    private static readonly IReadOnlyDictionary<bool, Action<CommandQueue, string>> RememberNewKey =
        new Dictionary<bool, Action<CommandQueue, string>>
        {
            [true] = (queue, key) => queue._knownKeyOrder.Enqueue(key),
            [false] = (_, _) => { },
        };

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

namespace Nexus.Core;

/// <summary>Something that happened to the Apollo session. Produced by an <see cref="ISessionSignalSource"/>.</summary>
public abstract record SessionSignal(DateTimeOffset At);

public sealed record SessionStarted(DateTimeOffset At, string? ClientName = null, string? ClientId = null) : SessionSignal(At);

public sealed record ClientDisconnected(DateTimeOffset At) : SessionSignal(At);

public sealed record ClientReconnected(DateTimeOffset At) : SessionSignal(At);

public sealed record SessionEnded(DateTimeOffset At) : SessionSignal(At);

/// <summary>Turns Apollo's behaviour (hooks, logs) into session signals.</summary>
public interface ISessionSignalSource
{
    string Name { get; }

    void Start(Func<SessionSignal, Task> sink);

    void Stop();
}

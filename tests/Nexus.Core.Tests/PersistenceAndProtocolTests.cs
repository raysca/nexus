using Nexus.Persistence;

namespace Nexus.Core.Tests;

public sealed class SqliteStateStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"nexus-test-{Guid.NewGuid():N}.db");

    [Fact]
    public void Baseline_round_trips()
    {
        using (var store = new SqliteStateStore(_path))
        {
            store.SaveBaseline(Desktops.Home());
        }

        using var reopened = new SqliteStateStore(_path);
        var baseline = reopened.LoadBaseline();
        Assert.NotNull(baseline);
        Assert.Empty(DesktopComparer.Compare(Desktops.Home(), baseline!));
    }

    [Fact]
    public void Dirty_session_survives_a_restart()
    {
        long id;
        using (var store = new SqliteStateStore(_path))
        {
            var session = new SessionRecord
            {
                State = SessionState.Streaming,
                ClientName = "Steam Deck",
                StartedAt = DateTimeOffset.UtcNow,
                PreSession = Desktops.Home(),
                Dirty = true,
            };
            id = store.CreateSession(session);
            store.AppendEvent(id, "state", new { to = "Streaming" });
        }

        using var reopened = new SqliteStateStore(_path);
        var dirty = reopened.LoadLatestDirtySession();
        Assert.NotNull(dirty);
        Assert.Equal(id, dirty!.Id);
        Assert.Equal(SessionState.Streaming, dirty.State);
        Assert.Equal("Steam Deck", dirty.ClientName);
        Assert.NotNull(dirty.PreSession);
        Assert.Single(reopened.LoadEvents(10));
    }

    [Fact]
    public void Cleared_session_is_no_longer_dirty()
    {
        using var store = new SqliteStateStore(_path);
        var session = new SessionRecord { State = SessionState.Streaming, StartedAt = DateTimeOffset.UtcNow, Dirty = true };
        store.CreateSession(session);

        session.Dirty = false;
        session.State = SessionState.Idle;
        session.EndedAt = DateTimeOffset.UtcNow;
        store.UpdateSession(session);

        Assert.Null(store.LoadLatestDirtySession());
        Assert.Equal(SessionState.Idle, store.LoadLatestSession()!.State);
    }

    [Fact]
    public void Settings_default_and_round_trip()
    {
        using var store = new SqliteStateStore(_path);
        Assert.Equal(20, store.LoadSettings().GraceSeconds);

        store.SaveSettings(new NexusSettings { GraceSeconds = 45, ConsoleModeEnabled = false });

        var settings = store.LoadSettings();
        Assert.Equal(45, settings.GraceSeconds);
        Assert.False(settings.ConsoleModeEnabled);
    }

    [Fact]
    public async Task Orchestrator_runs_against_the_real_store()
    {
        using var store = new SqliteStateStore(_path);
        var desktop = new FakeDesktop();
        store.SaveBaseline(desktop.Current);
        var delay = new FakeDelay();
        var display = new FakeDisplay(desktop);
        var orchestrator = new SessionOrchestrator(display, new FakeAudio(desktop), new FakePower(desktop), store, delay, new ListLog(), () => new NexusSettings());

        await orchestrator.HandleAsync(new SessionStarted(DateTimeOffset.UtcNow, "TV"));
        Assert.NotNull(store.LoadLatestDirtySession());

        await orchestrator.HandleAsync(new SessionEnded(DateTimeOffset.UtcNow));
        Assert.Null(store.LoadLatestDirtySession());
        Assert.Equal(SessionState.Idle, orchestrator.State);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
        }
    }
}

public sealed class PipeProtocolTests
{
    [Fact]
    public async Task Messages_round_trip()
    {
        using var stream = new MemoryStream();
        var request = new PipeRequest("signal", Signal: "started", ClientName: "Deck", Env: new() { ["APOLLO_CLIENT_NAME"] = "Deck" });

        await PipeProtocol.WriteAsync(stream, request);
        stream.Position = 0;
        var read = await PipeProtocol.ReadAsync<PipeRequest>(stream);

        Assert.NotNull(read);
        Assert.Equal("signal", read!.Type);
        Assert.Equal("started", read.Signal);
        Assert.Equal("Deck", read.Env!["APOLLO_CLIENT_NAME"]);
    }

    [Fact]
    public async Task End_of_stream_returns_null()
    {
        using var stream = new MemoryStream();

        Assert.Null(await PipeProtocol.ReadAsync<PipeRequest>(stream));
    }

    [Fact]
    public async Task Oversized_length_is_rejected()
    {
        using var stream = new MemoryStream([0xFF, 0xFF, 0xFF, 0x7F]);

        await Assert.ThrowsAsync<InvalidDataException>(() => PipeProtocol.ReadAsync<PipeRequest>(stream));
    }
}

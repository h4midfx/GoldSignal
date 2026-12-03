using GoldSignal.Core;
using GoldSignal.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GoldSignal.Tests;

public class Phase16Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"gs-p16-{Guid.NewGuid():N}");
    private readonly SignalStore _store;
    private readonly JournalAdmin _journal;

    public Phase16Tests()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir });
        _store = new SignalStore(options);
        _journal = new JournalAdmin(_store, options, NullLogger<JournalAdmin>.Instance);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private Signal Add(string key, SignalStatus status, bool? taken = null)
    {
        var s = new Signal { SetupKey = key, CreatedUtc = DateTime.UtcNow, Entry = 3650, StopLoss = 3640, Status = status, Taken = taken };
        Assert.True(_store.TryInsert(s));
        return s;
    }

    [Fact]
    public void Deleted_signal_is_gone_backed_up_and_never_sent_again()
    {
        var s = Add("BUY|1", SignalStatus.Closed);
        var backup = _journal.Delete(s.Id);
        Assert.NotNull(backup);
        Assert.True(File.Exists(Path.Combine(_dir, backup!)));
        Assert.Null(_store.Get(s.Id));
        Assert.False(_store.TryInsert(new Signal { SetupKey = "BUY|1", CreatedUtc = DateTime.UtcNow })); // same setup again
        Assert.Null(_journal.Delete(999));
    }

    [Fact]
    public void Wipe_keeps_open_signals()
    {
        Add("a", SignalStatus.Closed);
        Add("b", SignalStatus.Expired);
        var open = Add("c", SignalStatus.Active);
        var (n, backup) = _journal.DeleteFinished();
        Assert.Equal(2, n);
        Assert.NotNull(backup);
        Assert.Equal(open.Id, Assert.Single(_store.GetAll()).Id);
    }

    [Fact]
    public void Reset_clears_journal_marks_but_keeps_signals()
    {
        var s = Add("x", SignalStatus.Active, taken: true);
        Assert.Null(SignalTracker.ManualClose(s, 3655, DateTime.UtcNow));
        _store.Update(s);
        Add("y", SignalStatus.Closed, taken: false);

        Assert.Equal(2, _journal.ClearAll());
        Assert.All(_store.GetAll(), x => { Assert.Null(x.Taken); Assert.Null(x.MyResultR); });
        Assert.Equal(2, _store.GetAll().Count);
    }

    [Fact]
    public void Telegram_delete_asks_first_then_deletes_on_confirm()
    {
        var s = Add("t", SignalStatus.Closed);
        var (text, markup) = _journal.Command($"/journal del {s.Id}");
        Assert.Contains($"#{s.Id}", text);
        Assert.Contains($"jr:del:{s.Id}", markup);
        Assert.NotNull(_store.Get(s.Id)); // nothing deleted yet
        Assert.Contains("لغو", _journal.Confirmed("jr:no"));
        Assert.NotNull(_store.Get(s.Id));
        Assert.Contains("حذف شد", _journal.Confirmed($"jr:del:{s.Id}"));
        Assert.Null(_store.Get(s.Id));
        Assert.Null(_journal.Confirmed("buy:stars:s10")); // not ours
    }
}

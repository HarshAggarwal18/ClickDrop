using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ClickDrop.Core.Transfer;

namespace ClickDrop.App.Services;

/// <summary>
/// Every finished transfer, newest first, kept in this PC's own app data (not roaming). Names, sizes, sides and
/// results only: never file contents or anything copied. Up to 1000 entries; clear it any time in Settings.
/// </summary>
public sealed class TransferHistory
{
    private const int Max = 1000;
    private readonly object _lock = new();
    private readonly List<TransferSnapshot> _items;
    private Task _saving = Task.CompletedTask;

    public TransferHistory()
    {
        _items = Load();
    }

    private static string FilePath => Path.Combine(AppPaths.Local, "history.json");

    public event Action? Changed;

    public IReadOnlyList<TransferSnapshot> Items
    {
        get { lock (_lock) return _items.ToList(); }
    }

    public void Add(TransferSnapshot s)
    {
        if (!s.IsFinished) return;
        lock (_lock)
        {
            _items.RemoveAll(x => x.Id == s.Id);
            _items.Insert(0, s with { BytesPerSecond = 0 });
            if (_items.Count > Max) _items.RemoveRange(Max, _items.Count - Max);
        }
        SaveSoon();
        Changed?.Invoke();
    }

    public void Clear()
    {
        lock (_lock) _items.Clear();
        SaveSoon();
        Changed?.Invoke();
    }

    private void SaveSoon()
    {
        List<TransferSnapshot> copy;
        lock (_lock) copy = _items.ToList();
        _saving = _saving.ContinueWith(_ =>
        {
            try
            {
                Directory.CreateDirectory(AppPaths.Local);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(copy));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch (Exception e)
            {
                Log.Error("Couldn't save the transfer history", e);
            }
        }, TaskScheduler.Default);
    }

    private static List<TransferSnapshot> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<List<TransferSnapshot>>(File.ReadAllText(FilePath))?.Take(Max).ToList() ?? new();
        }
        catch (Exception e)
        {
            Log.Error("Transfer history unreadable; starting a new one", e);
        }
        return new();
    }

    /// <summary>Matches a search across file names, folders, the other device and the result.</summary>
    public static bool Matches(TransferSnapshot s, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        string q = query.Trim();
        return s.PeerName.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || s.Files.Any(f => f.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                || (f.SavedPath?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false));
    }
}

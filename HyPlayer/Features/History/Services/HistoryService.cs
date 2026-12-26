using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Notifications;
using HyPlayer.Domain.Settings;
using HyPlayer.NeteaseApi.Models.ResponseModels;
using HyPlayer.NeteaseProvider.Mappers;
using HyPlayer.Platform.AppData;
using HyPlayer.Platform.Serialization;
using HyPlayer.PlayCore.Abstraction.Interfaces.ProvidableItem;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.History.Services;

public sealed class HistoryService : IHistoryService
{
    private const string CurPlayingListHistoryKey = "curPlayingListHistory";
    private const string SongPlayHistoryFileName = "songPlayHistory";
    private const string SongHistoryInfoFileName = "songHistoryInfo";
    private const string UnnamedSongName = "未知歌曲";
    private const int SongHistoryLimit = 100;
    private readonly SearchHistoryStore _searchHistory = new(
        () => AppData.Current.LocalSettings.TryGet<string>("searchHistory", out var value) ? value : null,
        json => AppData.Current.LocalSettings.Set("searchHistory", json),
        error => LoadFailureNotifier.Record("搜索历史", error));
    private readonly SemaphoreSlim _songInfoGate = new(1, 1);
    private readonly IProvidableItemRangeProvidable _itemRangeProvider;
    private readonly IProviderKnownTypeIds _knownTypeIds;
    private readonly INotificationService _notification;
    private readonly LocalLibrarySettings _setting;

    public HistoryService(
        LocalLibrarySettings setting,
        IProvidableItemRangeProvidable itemRangeProvider,
        IProviderKnownTypeIds knownTypeIds,
        INotificationService notification)
    {
        _setting = setting;
        _itemRangeProvider = itemRangeProvider;
        _knownTypeIds = knownTypeIds;
        _notification = notification;
    }

    public void InitializeHistoryTrack()
    {
        var list = new List<string>();
        var settings = AppData.Current.LocalSettings;
        if (!settings.TryGet<string>("songHistory", out var songHistory) || songHistory.StartsWith("[{"))
            settings.Set("songHistory", JsonDefaults.Serialize(list));
        if (!settings.TryGet<string>("songlistHistory", out var songlistHistory) || songlistHistory.StartsWith("[{"))
            settings.Set("songlistHistory", JsonDefaults.Serialize(list));
        if (!settings.TryGet<string>(CurPlayingListHistoryKey, out var curPlaying) || curPlaying.StartsWith("[{"))
            settings.Set(CurPlayingListHistoryKey,
                JsonDefaults.Serialize(new CurPlayingListHistoryState(list, -1)));
    }

    public void AddNCSongHistory(string songId)
    {
        var list = JsonDefaults.Deserialize<List<string>>(
            AppData.Current.LocalSettings.Get("songHistory", "[]")) ?? [];

        var actualId = NormalizeStoredSongId(songId, _knownTypeIds.SingleSongTypeId);
        list.RemoveAll(item => string.Equals(
            NormalizeStoredSongId(item, _knownTypeIds.SingleSongTypeId), actualId, StringComparison.Ordinal));
        list.Insert(0, actualId);
        if (list.Count >= SongHistoryLimit)
            list.RemoveRange(SongHistoryLimit, list.Count - SongHistoryLimit);
        AppData.Current.LocalSettings.Set("songHistory", JsonDefaults.Serialize(list));
    }

    public async Task RememberSongAsync(string songId, SingleSongBase song)
    {
        var actualId = NormalizeStoredSongId(songId, _knownTypeIds.SingleSongTypeId);
        if (string.IsNullOrWhiteSpace(actualId) || !IsNamed(song))
            return;

        var entry = new SongHistoryEntry(
            actualId,
            song.Name,
            song.CreatorList?.Where(name => !string.IsNullOrWhiteSpace(name)).ToList() ?? [],
            song.Album?.Name,
            await TryGetCoverUrlAsync(song).ConfigureAwait(false),
            song.Duration);
        await _songInfoGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var entries = Remember(await ReadSongInfoAsync().ConfigureAwait(false), entry, SongHistoryLimit);
            var path = AppData.Current.GetPath(AppDataArea.Cache, SongHistoryInfoFileName);
            await File.WriteAllTextAsync(path, JsonDefaults.Serialize(entries)).ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            _songInfoGate.Release();
        }
    }

    internal static List<SongHistoryEntry> Remember(List<SongHistoryEntry> entries, SongHistoryEntry entry, int limit)
    {
        var result = new List<SongHistoryEntry>(entries.Count + 1) { entry };
        result.AddRange(entries.Where(item => !string.Equals(item.Id, entry.Id, StringComparison.Ordinal)));
        if (result.Count > limit)
            result.RemoveRange(limit, result.Count - limit);
        return result;
    }

    internal static bool IsNamed(SingleSongBase song)
    {
        return !string.IsNullOrWhiteSpace(song.Name) &&
               !string.Equals(song.Name, UnnamedSongName, StringComparison.Ordinal);
    }

    internal static List<SingleSongBase> RestoreUnnamedSongs(
        IReadOnlyList<string> songIds,
        IReadOnlyList<SingleSongBase> resolved,
        IReadOnlyList<SongHistoryEntry> remembered,
        string singleSongTypeId)
    {
        var resolvedById = new Dictionary<string, SingleSongBase>(StringComparer.Ordinal);
        foreach (var song in resolved)
            if (!string.IsNullOrEmpty(song.ActualId))
                resolvedById.TryAdd(song.ActualId, song);

        var rememberedById = new Dictionary<string, SongHistoryEntry>(StringComparer.Ordinal);
        foreach (var entry in remembered)
            rememberedById.TryAdd(entry.Id, entry);

        var result = new List<SingleSongBase>(songIds.Count);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var storedId in songIds)
        {
            var actualId = NormalizeStoredSongId(storedId ?? string.Empty, singleSongTypeId);
            if (string.IsNullOrWhiteSpace(actualId) || !used.Add(actualId))
                continue;

            resolvedById.TryGetValue(actualId, out var song);
            if ((song is null || !IsNamed(song)) && rememberedById.TryGetValue(actualId, out var entry))
                song = CreateSong(entry);
            if (song is not null)
                result.Add(song);
        }

        result.AddRange(resolved.Where(song => string.IsNullOrEmpty(song.ActualId) || !used.Contains(song.ActualId)));
        return result;
    }

    private static SingleSongBase CreateSong(SongHistoryEntry entry)
    {
        return new EmittedSongDto
        {
            Id = entry.Id,
            Name = entry.Name,
            Duration = entry.Duration,
            Album = new AlbumDto { Id = "0", Name = entry.Album, PictureUrl = entry.CoverUrl },
            Artists = entry.Artists.Select(name => new ArtistDto { Id = "0", Name = name }).ToArray()
        }.MapToNeteaseMusic();
    }

    private static async Task<string?> TryGetCoverUrlAsync(SingleSongBase song)
    {
        try
        {
            if (song is not IHasCover coverProvider)
                return null;

            return await coverProvider.GetCoverAsync().ConfigureAwait(false) is IResourceResultOf<Uri?> cover
                ? (await cover.GetResourceAsync().ConfigureAwait(false))?.GetLeftPart(UriPartial.Path)
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<List<SongHistoryEntry>> ReadSongInfoAsync()
    {
        try
        {
            var path = AppData.Current.GetPath(AppDataArea.Cache, SongHistoryInfoFileName);
            if (!File.Exists(path)) return [];
            var text = await File.ReadAllTextAsync(path).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(text)
                ? []
                : JsonDefaults.Deserialize<List<SongHistoryEntry>>(text) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public void AddSearchHistory(string text) => _searchHistory.Add(text);

    public void AddSonglistHistory(string playlistId)
    {
        var list = JsonDefaults.Deserialize<List<string>>(
            AppData.Current.LocalSettings.Get("songlistHistory", "[]")) ?? [];

        list.Remove(playlistId);
        list.Insert(0, playlistId);
        if (list.Count >= 100)
            list.RemoveRange(100, list.Count - 100);
        AppData.Current.LocalSettings.Set("songlistHistory", JsonDefaults.Serialize(list));
    }

    public async Task SetCurrentPlayingListHistoryAsync(List<string> songIds, int currentIndex)
    {
        var state = new CurPlayingListHistoryState(
            songIds,
            currentIndex >= 0 && currentIndex < songIds.Count ? currentIndex : -1);

        if (_setting.AdvancedMusicHistoryStorage)
            try
            {
                var path = AppData.Current.GetPath(AppDataArea.Cache, SongPlayHistoryFileName);
                await File.WriteAllTextAsync(path, JsonDefaults.Serialize(state)).ConfigureAwait(false);
            }
            catch
            {
            }
        else
            AppData.Current.LocalSettings.Set(CurPlayingListHistoryKey, JsonDefaults.Serialize(state));
    }

    public Task ClearHistoryAsync()
    {
        var list = new List<string>();
        var settings = AppData.Current.LocalSettings;
        settings.Set("songlistHistory", JsonDefaults.Serialize(list));
        settings.Set("songHistory", JsonDefaults.Serialize(list));
        settings.Set("searchHistory", JsonDefaults.Serialize(list));
        settings.Set(CurPlayingListHistoryKey,
            JsonDefaults.Serialize(new CurPlayingListHistoryState(list, -1)));

        TryDelete(AppData.Current.GetPath(AppDataArea.Cache, SongPlayHistoryFileName));
        TryDelete(AppData.Current.GetPath(AppDataArea.Cache, SongHistoryInfoFileName));
        return Task.CompletedTask;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    public async Task ClearCurrentPlayingListHistoryAsync()
    {
        await SetCurrentPlayingListHistoryAsync([], -1);
    }

    public async Task<List<SingleSongBase>> GetSongHistoryAsync()
    {
        try
        {
            var songIds = JsonDefaults.Deserialize<List<string>>(
                AppData.Current.LocalSettings.Get("songHistory", "[]")) ?? [];
            return RestoreUnnamedSongs(
                songIds,
                await LoadProviderSongsAsync(songIds),
                await ReadSongInfoAsync(),
                _knownTypeIds.SingleSongTypeId);
        }
        catch (Exception e)
        {
            _notification.ShowException("储存歌曲记录时发生错误", e);
        }

        return [];
    }

    public List<string> GetSearchHistory() => _searchHistory.GetItems();

    public async Task<List<SingleSongBase>> GetCurrentPlayingListHistoryAsync()
    {
        return (await GetCurrentPlayingListHistoryStateAsync()).Songs;
    }

    public async Task<CurPlayingListHistoryResult> GetCurrentPlayingListHistoryStateAsync()
    {
        var resultSongs = new List<SingleSongBase>();
        var historyState = await ReadCurrentPlayingListHistoryStateAsync();
        var trackIds = historyState.SongIds;

        if (trackIds == null || trackIds.Count == 0)
            return new CurPlayingListHistoryResult(resultSongs, -1);
        var nowIndex = 0;
        while (nowIndex * 500 < trackIds.Count)
        {
            var nowIds = trackIds.GetRange(nowIndex * 500, Math.Min(500, trackIds.Count - nowIndex * 500));
            var songs = await LoadProviderSongsAsync(nowIds);
            nowIndex++;
            resultSongs.AddRange(songs);
        }

        var currentIndex = historyState.CurrentIndex;
        if (currentIndex < 0 || currentIndex >= resultSongs.Count)
            currentIndex = resultSongs.Count > 0 ? 0 : -1;

        return new CurPlayingListHistoryResult(resultSongs, currentIndex);
    }

    private async Task<CurPlayingListHistoryState> ReadCurrentPlayingListHistoryStateAsync()
    {
        string text;
        if (_setting.AdvancedMusicHistoryStorage)
        {
            var path = AppData.Current.GetPath(AppDataArea.Cache, SongPlayHistoryFileName);
            text = File.Exists(path) ? await File.ReadAllTextAsync(path).ConfigureAwait(false) : string.Empty;
        }
        else
        {
            text = AppData.Current.LocalSettings.Get(CurPlayingListHistoryKey, "[]");
        }

        return ParseCurrentPlayingListHistoryState(text);
    }

    private async Task<List<SingleSongBase>> LoadProviderSongsAsync(List<string> songIds)
    {
        if (songIds.Count == 0)
            return [];

        var providerSongIds = BuildProviderSongIds(songIds, _knownTypeIds.SingleSongTypeId);
        var items = await _itemRangeProvider.GetProvidableItemsRangeAsync(providerSongIds);
        return items.OfType<SingleSongBase>().ToList();
    }

    internal static List<string> BuildProviderSongIds(IEnumerable<string> songIds, string singleSongTypeId)
    {
        return songIds
            .Where(songId => !string.IsNullOrWhiteSpace(songId))
            .Select(songId => singleSongTypeId + NormalizeStoredSongId(songId, singleSongTypeId))
            .ToList();
    }

    private static string NormalizeStoredSongId(string songId, string singleSongTypeId)
    {
        return songId.StartsWith(singleSongTypeId, StringComparison.Ordinal)
            ? songId[singleSongTypeId.Length..]
            : songId;
    }

    private static CurPlayingListHistoryState ParseCurrentPlayingListHistoryState(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new CurPlayingListHistoryState([], -1);

        try
        {
            if (text.TrimStart().StartsWith("["))
            {
                var oldList = JsonDefaults.Deserialize<List<string>>(text) ?? [];
                return new CurPlayingListHistoryState(oldList, 0);
            }

            var state = JsonDefaults.Deserialize<CurPlayingListHistoryState>(text);
            return state ?? new CurPlayingListHistoryState([], -1);
        }
        catch
        {
            var oldList = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).ToList();
            return new CurPlayingListHistoryState(oldList, 0);
        }
    }
}

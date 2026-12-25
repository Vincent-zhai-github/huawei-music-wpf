using HuaweiMusic.Core;

namespace HuaweiMusic.Core.Tests;

public class WriteControllerTests
{
    private sealed class FakeApi : IWriteApi
    {
        public List<Playlist> Items { get; set; } =
            [new Playlist("owned", "Original", null, null, PlaylistKind.Owned, null)];

        public bool Favorite { get; set; }

        public string Description { get; set; } = "";

        public List<string[]> Writes { get; } = [];

        public Func<Task<PlaylistList>>? PlaylistsOverride { get; set; }

        public Func<Task<bool>>? FavoriteExistOverride { get; set; }

        public Func<string, bool, Task>? SetFavoriteOverride { get; set; }

        public Func<string, IReadOnlyList<string>, Task<string?>>? CreatePlaylistOverride { get; set; }

        public Func<string, string, Task>? UpdateDescriptionOverride { get; set; }

        public Func<string, Task>? DeletePlaylistOverride { get; set; }

        public Task<PlaylistList> PlaylistsAsync()
        {
            if (PlaylistsOverride != null)
            {
                return PlaylistsOverride();
            }

            return Task.FromResult(new PlaylistList(Items, false));
        }

        public Task<bool> FavoriteExistAsync(string id)
        {
            if (FavoriteExistOverride != null)
            {
                return FavoriteExistOverride();
            }

            return Task.FromResult(Favorite);
        }

        public Task SetFavoriteAsync(string id, bool favorite)
        {
            if (SetFavoriteOverride != null)
            {
                return SetFavoriteOverride(id, favorite);
            }

            Writes.Add(["favorite", id]);
            Favorite = favorite;
            return Task.CompletedTask;
        }

        public Task<string?> CreatePlaylistAsync(string name, IReadOnlyList<string> trackIds)
        {
            if (CreatePlaylistOverride != null)
            {
                return CreatePlaylistOverride(name, trackIds);
            }

            Writes.Add(["create"]);
            Items = [.. Items, new Playlist("new", name, null, null, PlaylistKind.Owned, null)];
            return Task.FromResult<string?>("new");
        }

        public Task<PlaylistDetail> PlaylistDetailAsync(string id)
        {
            var playlist = new Playlist(id, "Original", null, null, PlaylistKind.Owned, Description);
            return Task.FromResult(new PlaylistDetail(playlist, [], 0, false));
        }

        public Task UpdateDescriptionAsync(string id, string description)
        {
            if (UpdateDescriptionOverride != null)
            {
                return UpdateDescriptionOverride(id, description);
            }

            Writes.Add(["description", id]);
            Description = description;
            return Task.CompletedTask;
        }

        public Task DeletePlaylistAsync(string id)
        {
            if (DeletePlaylistOverride != null)
            {
                return DeletePlaylistOverride(id);
            }

            Writes.Add(["delete", id]);
            Items = Items.Where(item => item.Id != id).ToList();
            return Task.CompletedTask;
        }
    }

    private sealed class MemoryIntentStore(
        Func<Task<PendingCreateIntent?>> load,
        Func<PendingCreateIntent?, Task> save) : IWriteIntentStore
    {
        public Task<PendingCreateIntent?> LoadAsync()
        {
            return load();
        }

        public Task SaveAsync(PendingCreateIntent? intent)
        {
            return save(intent);
        }
    }

    private static (FakeApi Api, WriteController Controller) Fixture()
    {
        var api = new FakeApi();
        return (api, new WriteController(api));
    }

    [Fact]
    public async Task Favorite_Writes_Are_Idempotent_And_Verified_By_Read_Back()
    {
        var (api, controller) = Fixture();
        Assert.False(await controller.SetFavorite("song", false));
        Assert.Empty(api.Writes);
        Assert.True(await controller.SetFavorite("song", true));
        Assert.True(await controller.SetFavorite("song", true));
        Assert.Single(api.Writes);
    }

    [Fact]
    public async Task Timed_Out_Applied_Favorite_Write_Is_Confirmed_Without_Second_Write()
    {
        var api = new FakeApi();
        var current = false;
        var count = 0;
        api.FavoriteExistOverride = () => Task.FromResult(current);
        api.SetFavoriteOverride = (_, _) =>
        {
            count += 1;
            current = true;
            return Task.FromException(new InvalidOperationException("timeout"));
        };
        var controller = new WriteController(api);
        Assert.True(await controller.SetFavorite("song", true));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Unconfirmed_Favorite_Writes_Cannot_Be_Blindly_Repeated()
    {
        var api = new FakeApi();
        var writes = 0;
        api.SetFavoriteOverride = (_, _) =>
        {
            writes += 1;
            return Task.FromException(new InvalidOperationException("timeout"));
        };
        var controller = new WriteController(api);
        var first = await Assert.ThrowsAsync<WriteOutcomeException>(
            () => controller.SetFavorite("song", true));
        Assert.Contains("待确认", first.Message);
        var second = await Assert.ThrowsAsync<WriteOutcomeException>(
            () => controller.SetFavorite("song", true));
        Assert.Contains("待确认", second.Message);
        Assert.Equal(1, writes);
    }

    [Fact]
    public async Task Description_And_Deletion_Reject_Non_Owned_Ids_Before_Any_Write()
    {
        var (api, controller) = Fixture();
        var descriptionError = await Assert.ThrowsAsync<WriteOutcomeException>(
            () => controller.UpdateDescription("collected", "text"));
        Assert.Equal(WriteErrorKind.Permission, descriptionError.Kind);
        var deleteError = await Assert.ThrowsAsync<WriteOutcomeException>(
            () => controller.DeletePlaylist("collected"));
        Assert.Equal(WriteErrorKind.Permission, deleteError.Kind);
        Assert.Empty(api.Writes);
    }

    [Fact]
    public async Task Description_Writes_Require_Exact_Read_Back_Not_Http_Success()
    {
        var api = new FakeApi();
        api.UpdateDescriptionOverride = (_, _) => Task.CompletedTask;
        var controller = new WriteController(api);
        var error = await Assert.ThrowsAsync<WriteOutcomeException>(
            () => controller.UpdateDescription("owned", "changed"));
        Assert.Contains("待确认", error.Message);
    }

    [Fact]
    public async Task Playlist_Deletion_Verifies_Disappearance_Using_Read_Back()
    {
        var (api, controller) = Fixture();
        Assert.Equal("owned", await controller.DeletePlaylist("owned"));
        var write = Assert.Single(api.Writes);
        Assert.Equal(["delete", "owned"], write);
        var unchanged = new FakeApi();
        unchanged.DeletePlaylistOverride = _ => Task.CompletedTask;
        var controller2 = new WriteController(unchanged);
        var error = await Assert.ThrowsAsync<WriteOutcomeException>(
            () => controller2.DeletePlaylist("owned"));
        Assert.Contains("待确认", error.Message);
    }

    [Fact]
    public async Task Creation_Uses_A_Baseline_And_Confirms_The_New_Owned_Id()
    {
        var (api, controller) = Fixture();
        Assert.Equal("new", await controller.CreatePlaylist("Temporary", ["song"]));
        Assert.Single(api.Writes);
    }

    [Fact]
    public async Task Creation_Timeout_Blocks_Every_Repeat_Until_Object_Is_Identifiable()
    {
        var api = new FakeApi();
        var count = 0;
        var visible = false;
        api.PlaylistsOverride = () => Task.FromResult(new PlaylistList(
            visible ? [new Playlist("new", "Temporary", null, null, PlaylistKind.Owned, null)] : [],
            false));
        api.CreatePlaylistOverride = (_, _) =>
        {
            count += 1;
            return Task.FromException<string?>(new InvalidOperationException("timeout"));
        };
        var controller = new WriteController(api);
        var first = await Assert.ThrowsAsync<WriteOutcomeException>(
            () => controller.CreatePlaylist("Temporary", ["song"]));
        Assert.Contains("待确认", first.Message);
        var second = await Assert.ThrowsAsync<WriteOutcomeException>(
            () => controller.CreatePlaylist("Another", ["song"]));
        Assert.Contains("待确认", second.Message);
        Assert.Equal(1, count);
        visible = true;
        Assert.Equal("new", await controller.CreatePlaylist("Temporary", ["song"]));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Unresolved_Creation_Intent_Survives_Controller_Replacement()
    {
        PendingCreateIntent? intent = null;
        var store = new MemoryIntentStore(
            () => Task.FromResult(intent),
            value =>
            {
                intent = value;
                return Task.CompletedTask;
            });
        var api = new FakeApi();
        api.PlaylistsOverride = () => Task.FromResult(new PlaylistList([], false));
        var writes = 0;
        api.CreatePlaylistOverride = (_, _) =>
        {
            writes += 1;
            return Task.FromException<string?>(new InvalidOperationException("timeout"));
        };
        var first = await Assert.ThrowsAsync<WriteOutcomeException>(
            () => new WriteController(api, store).CreatePlaylist("Temporary", ["song"]));
        Assert.Contains("待确认", first.Message);
        Assert.NotNull(intent);
        Assert.Equal("Temporary", intent!.Name);
        Assert.Empty(intent.Baseline!);
        Assert.Null(intent.Id);
        var second = await Assert.ThrowsAsync<WriteOutcomeException>(
            () => new WriteController(api, store).CreatePlaylist("Temporary", ["song"]));
        Assert.Contains("待确认", second.Message);
        Assert.Equal(1, writes);
    }

    [Fact]
    public async Task Concurrent_Writes_Are_Rejected_Instead_Of_Duplicating_Mutation()
    {
        var api = new FakeApi();
        var gate = new TaskCompletionSource();
        api.FavoriteExistOverride = () => gate.Task.ContinueWith(_ => true);
        var controller = new WriteController(api);
        var first = controller.SetFavorite("song", true);
        Assert.True(controller.Busy);
        var concurrent = await Assert.ThrowsAsync<WriteOutcomeException>(
            () => controller.SetFavorite("song", false));
        Assert.Contains("正在进行", concurrent.Message);
        gate.SetResult();
        Assert.True(await first);
        Assert.False(controller.Busy);
    }

    [Fact]
    public async Task Truncated_List_Cannot_Prove_A_Creation_Baseline_Or_Deletion()
    {
        var api = new FakeApi();
        api.PlaylistsOverride = () => Task.FromResult(new PlaylistList(
            [new Playlist("owned", "Original", null, null, PlaylistKind.Owned, null)],
            true));
        var controller = new WriteController(api);
        var baselineError = await Assert.ThrowsAsync<WriteOutcomeException>(
            () => controller.CreatePlaylist("Temporary", ["song"]));
        Assert.Contains("基线", baselineError.Message);
        Assert.Empty(api.Writes);
        var deleteError = await Assert.ThrowsAsync<WriteOutcomeException>(
            () => controller.DeletePlaylist("owned"));
        Assert.Contains("待确认", deleteError.Message);
    }
}

using System.Net;
using System.Net.Http;
using System.Text;
using HuaweiMusic.Core;

namespace HuaweiMusic.Core.Tests;

public sealed class OperationPageTests
{
    private const string Response = """
    {
      "result": { "resultCode": "000000", "resultMessage": "Success!" },
      "pageDisplayType": "0",
      "columnInfoExs": [
          {
            "columnInfo": { "contentID": "c1", "contentName": "歌单推荐", "contentType": "4" },
            "contentSimpleInfos": [
              { "contentID": "p1", "contentName": "深夜好歌", "contentType": "4", "subTitle": "编辑精选", "totalCount": "120", "picture": { "bigImgURL": "https://x.dbankcdn.cn/p1.jpg" } },
              { "contentID": "p2", "contentName": "已下架", "contentType": "4", "status": "0" },
              { "contentName": "缺少 ID", "contentType": "4" }
            ]
          },
          {
            "columnInfo": { "contentID": "c2", "contentName": "最新音乐", "contentType": "1" },
            "contentSimpleInfos": [
              { "contentID": "s1", "contentName": "晴天", "contentType": "1", "artistName": "周杰伦", "times": "98200000", "picture": { "bigImgURL": "https://x.dbankcdn.cn/s1.jpg" } }
            ]
          },
          {
            "columnInfo": { "contentID": "c3", "contentName": "空栏目", "contentType": "4" },
            "contentSimpleInfos": []
          },
          {
            "columnInfo": { "contentID": "c4", "contentType": "8" },
            "contentSimpleInfos": [
              { "contentID": "b1", "contentName": "无标题栏目", "contentType": "8" }
            ]
          }
        ]
    }
    """;

    [Fact]
    public void OperationPageFromKeepsUsableColumnsAndMapsItemKinds()
    {
        var page = Library.OperationPageFrom(TestJson.Parse(Response), 1002);

        Assert.Equal(1002, page.PageType);
        Assert.Equal(2, page.Columns.Count);

        var playlists = page.Columns[0];
        Assert.Equal("c1", playlists.Id);
        Assert.Equal("歌单推荐", playlists.Title);
        Assert.Equal("4", playlists.ContentType);
        Assert.Single(playlists.Items);

        var item = playlists.Items[0];
        Assert.Equal("p1", item.Id);
        Assert.Equal("深夜好歌", item.Title);
        Assert.Equal(OperationItemKind.Playlist, item.Kind);
        Assert.Equal("编辑精选", item.Subtitle);
        Assert.Equal("https://x.dbankcdn.cn/p1.jpg", item.CoverUrl);
        Assert.Equal(120, item.TotalCount);

        var songs = page.Columns[1];
        Assert.Equal("最新音乐", songs.Title);
        Assert.Single(songs.Items);
        Assert.Equal(OperationItemKind.Song, songs.Items[0].Kind);
        Assert.Equal("周杰伦", songs.Items[0].Subtitle);
        Assert.Equal(98200000, songs.Items[0].PlayCount);
    }

    [Fact]
    public void OperationPageFromToleratesMissingColumnArray()
    {
        var empty = Library.OperationPageFrom(TestJson.Parse("""{"result":{"resultCode":"000000"}}"""), 7);
        Assert.Equal(7, empty.PageType);
        Assert.Empty(empty.Columns);

        var notArray = Library.OperationPageFrom(TestJson.Parse("""{"columnInfoExs":"oops"}"""), 7);
        Assert.Empty(notArray.Columns);
    }

    [Fact]
    public void OperationPageFromMapsAlbumChartAndBannerKinds()
    {
        const string body = """
        {
          "columnInfoExs": [{
            "columnInfo": { "contentID": "c", "contentName": "混合", "contentType": "2" },
            "contentSimpleInfos": [
              { "contentID": "a", "contentName": "专辑", "contentType": "2" },
              { "contentID": "h", "contentName": "榜单", "contentType": "7" },
              { "contentID": "n", "contentName": "Banner", "contentType": "8" },
              { "contentID": "o", "contentName": "其它", "contentType": "11" }
            ]
          }]
        }
        """;
        var columns = Library.OperationPageFrom(TestJson.Parse(body), 7).Columns;
        Assert.Single(columns);
        Assert.Equal(
            new[] { OperationItemKind.Album, OperationItemKind.Chart, OperationItemKind.Banner, OperationItemKind.Other },
            columns[0].Items.Select(item => item.Kind));
    }

    [Fact]
    public void OperationPageFromTreatsH5CampaignItemsInsideBannerColumnsAsBanners()
    {
        const string body = """
        {
          "columnInfoExs": [{
            "columnInfo": { "contentID": "b", "contentName": "Banner自运营", "contentType": "8" },
            "contentSimpleInfos": [
              { "contentID": "P1", "contentName": "The Weeknd 新歌上线", "contentType": "11", "status": "1", "picture": { "bigImgURL": "https://x.dbankcdn.cn/b1.jpg" } },
              { "contentID": "P2", "contentName": "第二张", "contentType": "11", "status": "1" }
            ]
          }]
        }
        """;
        var columns = Library.OperationPageFrom(TestJson.Parse(body), 7).Columns;
        Assert.Single(columns);
        Assert.Equal("8", columns[0].ContentType);
        Assert.Equal(2, columns[0].Items.Count);
        Assert.All(columns[0].Items, item => Assert.Equal(OperationItemKind.Banner, item.Kind));
        Assert.Equal("https://x.dbankcdn.cn/b1.jpg", columns[0].Items[0].CoverUrl);
    }

    [Fact]
    public async Task OperationPageSendsPageTypeAndRecommendationFlag()
    {
        Uri? capturedUrl = null;
        string? authorization = null;
        HttpFetch fetch = (request, _) =>
        {
            capturedUrl = request.RequestUri;
            authorization = request.Headers.TryGetValues("Authorization", out var values)
                ? string.Join(",", values)
                : null;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"result\":{\"resultCode\":\"000000\"}}", Encoding.UTF8, "application/json"),
            });
        };

        await new MusicClient(null, fetch).OperationPage(1002, hasRecommend: true);

        Assert.NotNull(capturedUrl);
        Assert.EndsWith("/music-operation-service/v1/service/page/detail/all", capturedUrl!.AbsolutePath);
        Assert.Contains("pageType=1002", capturedUrl.Query);
        Assert.Contains("hasRecommend=1", capturedUrl.Query);
        Assert.DoesNotContain("token=", authorization);
    }

    [Fact]
    public async Task OperationPageRejectsInvalidPageType()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => new MusicClient(null).OperationPage(0));
    }
}

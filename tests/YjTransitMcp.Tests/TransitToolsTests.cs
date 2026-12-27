using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;

namespace YjTransitMcp.Tests;

public class TransitToolsTests
{
    private sealed class FakeHttp(string body) : HttpMessageHandler, IHttpClientFactory
    {
        public List<Uri> Requests { get; } = [];

        public HttpClient CreateClient(string name) =>
            new(this, disposeHandler: false) { BaseAddress = new Uri(TransitClient.BaseUrl) };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(body) });
        }
    }

    private static TransitTools CreateTools(FakeHttp http) =>
        new(new TransitClient(http, NullLogger<TransitClient>.Instance));

    [Fact]
    public async Task SearchStations_GroupsSuggestionsAndCachesTrimmedQuery()
    {
        using var http = new FakeHttp("""
            {"result":[{"id":"st","suggest":"新宿"},{"id":"bu","suggest":"新宿駅西口"},
                       {"id":"la","suggest":"新宿御苑"},{"id":"st","suggest":" "}]}
            """);
        var tools = CreateTools(http);
        var result = JsonSerializer.SerializeToElement(await tools.SearchStations(" shinjuku "));
        Assert.Equal("新宿", Assert.Single(result.GetProperty("stations").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal("新宿駅西口", result.GetProperty("bus_stops")[0].GetProperty("name").GetString());
        Assert.Equal("新宿御苑", result.GetProperty("landmarks")[0].GetProperty("name").GetString());
        await tools.SearchStations("shinjuku");
        Assert.Equal("/api/suggest?value=shinjuku", Assert.Single(http.Requests).PathAndQuery);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchRoute_EncodesArrivalQueryAndReturnsOptionalStops(bool includeStops)
    {
        using var http = new FakeHttp("""
            <script id="__NEXT_DATA__" type="application/json">
            {"props":{"pageProps":{"naviSearchParam":{
              "displayInfo":{"fromName":"東京","toName":"新宿"},
              "featureInfoList":[{
                "summaryInfo":{"totalPrice":"1,230","departureTime":"10:02","arrivalTime":"10:16"},
                "edgeInfoList":[
                  {"stationName":"東京","railName":"中央線",
                   "stopStationList":[{"name":"神田","departureTime":"10:04"}]},
                  {"stationName":"新宿"}]
              }]
            }}}}
            </script>
            """);
        var result = JsonSerializer.SerializeToElement(await CreateTools(http).SearchRoute(
            " 東京 ", "新宿", via: [" 神田 ", ""], date: "2026-01-05", time: "10:17",
            time_type: "arrival", include_stops: includeStops));
        var query = System.Web.HttpUtility.ParseQueryString(Assert.Single(http.Requests).Query);
        Assert.Equal("東京", query["from"]);
        Assert.Equal("神田", query["via"]);
        Assert.Equal("4", query["type"]);
        Assert.Equal("1", query["m1"]);
        Assert.Equal("7", query["m2"]);

        var route = result.GetProperty("routes")[0];
        Assert.Equal(1230, route.GetProperty("fare").GetInt32());
        var segment = route.GetProperty("segments")[0];
        Assert.Equal("中央線", segment.GetProperty("line").GetString());
        var stops = segment.GetProperty("stops");
        if (includeStops)
            Assert.Equal("神田", stops[0].GetProperty("name").GetString());
        else
            Assert.Equal(JsonValueKind.Null, stops.ValueKind);
    }

    [Fact]
    public async Task SearchRoute_ReportsMissingPageData()
    {
        using var http = new FakeHttp("<html></html>");
        var error = await Assert.ThrowsAsync<McpException>(() => CreateTools(http).SearchRoute("東京", "新宿"));
        Assert.Contains("読み取れません", error.Message);
    }

    [Theory]
    [InlineData("date", "2026-02-29", "10:00", "time")]
    [InlineData("time", "2026-01-01", "24:00", "time")]
    [InlineData("sort", "2026-01-01", "10:00", "unknown")]
    public async Task SearchRoute_RejectsInvalidOptionsBeforeRequest(string field, string date, string time, string sort)
    {
        using var http = new FakeHttp("");
        var error = await Assert.ThrowsAsync<McpException>(() =>
            CreateTools(http).SearchRoute("東京", "新宿", date: date, time: time, sort: sort));
        Assert.StartsWith(field, error.Message);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task SearchStations_RejectsBlankQuery()
    {
        using var http = new FakeHttp("");
        await Assert.ThrowsAsync<McpException>(() => CreateTools(http).SearchStations(" "));
        Assert.Empty(http.Requests);
    }
}

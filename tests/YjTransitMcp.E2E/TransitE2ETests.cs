using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace YjTransitMcp.E2E;

public class TransitE2ETests
{
    private static async Task<JsonElement> CallAsync(string tool, Dictionary<string, object?> arguments)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var transport = new StdioClientTransport(new()
        {
            Command = "dotnet",
            Arguments = [Path.Combine(AppContext.BaseDirectory, "yj-transit-mcp.dll")]
        });
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        var result = await client.CallToolAsync(tool, arguments, cancellationToken: timeout.Token);
        var text = Assert.Single(result.Content.OfType<TextContentBlock>()).Text;
        Assert.False(result.IsError == true, text);
        return JsonSerializer.Deserialize<JsonElement>(text);
    }

    [Fact]
    public async Task SearchStations_RomanizedQueryReturnsShinjuku()
    {
        var result = await CallAsync("search_stations", new() { ["query"] = "shinjuku" });
        var station = Assert.Single(result.GetProperty("stations").EnumerateArray(),
            s => s.GetProperty("name").GetString() == "新宿");
        Assert.Equal("シンジュク", station.GetProperty("yomi").GetString());
        Assert.StartsWith("東京", station.GetProperty("prefecture").GetString());
    }

    [Fact]
    public async Task SearchRoute_TokyoToShinjukuReturnsDirectTrainWithFareAndStops()
    {
        // 深夜の実行でも日中の列車を検索する。時刻表や運賃の改定は許容する。
        var result = await CallAsync("search_route", new()
        {
            ["from"] = "東京", ["to"] = "新宿", ["time"] = "10:00", ["include_stops"] = true
        });
        Assert.Equal("東京", result.GetProperty("from").GetString());
        Assert.Equal("新宿", result.GetProperty("to").GetString());
        var routes = result.GetProperty("routes").EnumerateArray().ToArray();
        Assert.NotEmpty(routes);
        Assert.All(routes, r =>
        {
            Assert.Matches(@"^\d{1,2}:[0-5]\d$", r.GetProperty("departure").GetString());
            Assert.Matches(@"^\d{1,2}:[0-5]\d$", r.GetProperty("arrival").GetString());
            Assert.True(r.GetProperty("fare").GetInt32() > 0);
            Assert.NotEmpty(r.GetProperty("segments").EnumerateArray());
        });

        var direct = routes.First(r => r.GetProperty("transfers").GetInt32() == 0
            && r.GetProperty("segments").GetArrayLength() == 1);
        var train = direct.GetProperty("segments")[0];
        Assert.Equal("train", train.GetProperty("kind").GetString());
        Assert.Contains("中央", train.GetProperty("line").GetString());
        Assert.Equal("東京", train.GetProperty("from").GetProperty("name").GetString());
        Assert.Equal("新宿", train.GetProperty("to").GetProperty("name").GetString());
        var stops = train.GetProperty("stops");
        Assert.Equal(train.GetProperty("stop_count").GetInt32(), stops.GetArrayLength());
        Assert.Contains(stops.EnumerateArray(), s => s.GetProperty("name").GetString() == "御茶ノ水");
    }
}

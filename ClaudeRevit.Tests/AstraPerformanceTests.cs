using System;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClaudeRevit.Services;
using ClaudeRevit.Tools;
using Xunit;

namespace ClaudeRevit.Tests;

public class AstraPerformanceTests
{
    [Fact]
    public void SpatialIndexMatchesBruteForceIncludingTouchingAndDegenerateBoxes()
    {
        var rng = new Random(4321);
        Bounds3 Box()
        {
            int x = rng.Next(-30,30), y = rng.Next(-30,30), z = rng.Next(-30,30);
            return new(x,y,z,x+rng.Next(12),y+rng.Next(12),z+rng.Next(12));
        }
        var boxes = Enumerable.Range(0,2000).Select(i => (Box: Box(), Id:i)).ToArray();
        var index = new SpatialIndex(boxes);
        for (int i=0; i<200; i++)
        {
            var q = Box();
            Assert.Equal(boxes.Where(b => b.Box.Overlaps(q)).Select(b => b.Id), index.Find(q).OrderBy(n => n));
        }
        Assert.True(new Bounds3(0,0,0,1,1,1).Overlaps(new(1,1,1,2,2,2)));
        Assert.Empty(new SpatialIndex(Array.Empty<(Bounds3,int)>()).Find(Box()));
    }

    [Fact]
    public async Task BufferCoalescesAndFlushesOnExit()
    {
        var text = new StringBuilder();
        int calls = 0;
        await using (var buffer = new DeltaBuffer(a => { a(); return Task.CompletedTask; }, t => { text.Append(t); calls++; }))
            for (int i = 0; i < 1000; i++) buffer.Add(i + " ");
        Assert.Equal(string.Concat(Enumerable.Range(0,1000).Select(i => i + " ")), text.ToString());
        Assert.InRange(calls,1,999);
    }

    [Theory]
    [InlineData("Сколько стен?", true)]
    [InlineData("сколько стен и проверь проект", false)]
    [InlineData("создай стену", false)]
    [InlineData("count doors", true)]
    [InlineData("continue", false)]
    public void AutoOnlyReducesTrivialReads(string prompt, bool simple)
    {
        var model = new CodexModel("m", "Model", "medium", new[]{"low","medium","high","persistent"}, true);
        Assert.Equal(simple, CodexModels.SimpleRead(prompt));
        Assert.Equal(simple ? "low":"high", CodexModels.AutomaticEffort(model, CodexModels.SimpleRead(prompt)));
        Assert.Equal("persistent", CodexModels.Select(new[]{model}, "m", "persistent").Effort);
        Assert.Equal("medium", CodexModels.AutomaticEffort(model with { Efforts = new[]{"medium"} }, false));
    }

    [Fact]
    public void ResponsesUtf8RoundTripsImagesAndCyrillicWithoutCompaction()
    {
        var turns = new[]{new ApiTurn { Blocks = new(){ new ChatTextBlock("сколько окон?") }}};
        JsonObject Request() => OpenAIResponses.BuildRequest("gpt-6.3-astra","Правила",turns,"контекст",new(),automatic:true);
        Assert.Equal("low",Request()["reasoning"]!["effort"]!.GetValue<string>());
        turns[0].Blocks.Add(new ChatImageBlock("image/png","YWJj"));
        var request = Request();
        Assert.Equal("high",request["reasoning"]!["effort"]!.GetValue<string>());
        var bytes = OpenAIResponses.Encode(request);
        Assert.True(JsonNode.DeepEquals(request, JsonNode.Parse(bytes)));
        Assert.True(bytes.Length < Encoding.UTF8.GetByteCount(request.ToJsonString()));
    }

    [Fact]
    public void ToolMetricsAreThreadSafe()
    {
        Parallel.For(0,100,i => ToolProfile.Record("test-call",System.Diagnostics.Stopwatch.GetTimestamp(),i%2==0));
        Assert.Contains("test-call | 100 | 50 |",ToolProfile.Report());
    }

    [Theory]
    [InlineData("click", "[]")]
    [InlineData("keypress", "[]")]
    [InlineData("screenshot", "[{}]")]
    public void ComputerUseRejectsActionsOrSafetyChecks(string action, string checks)
    {
        var response = JsonNode.Parse($$"""
            {"status":"completed","output":[{"type":"computer_call","call_id":"call1",
            "actions":[{"type":"{{action}}"}],"pending_safety_checks":{{checks}}}]}
            """)!;
        Assert.Throws<InvalidOperationException>(() => OpenAIResponses.ScreenshotCall(response));
    }

    [Fact]
    public async Task ComputerUseSendsOneScreenshotWithCallIdAndTotalsUsage()
    {
        using var client = new System.Net.Http.HttpClient(new ScreenReply());
        var body = OpenAIResponses.BuildRequest("gpt-6.3-astra","",Array.Empty<ApiTurn>(),"",new());
        int calls = 0;
        var turn = await OpenAIResponses.SendAsync("https://api.openai.com/v1","test",body,
            _ => Task.CompletedTask,default,client,_ => { calls++; return Task.FromResult("YWJj"); });
        Assert.Equal(1, calls);
        Assert.Equal(24, turn.InputTokens);
        Assert.Equal("Checked", Assert.IsType<ChatTextBlock>(Assert.Single(turn.Blocks)).Text);
    }

    private sealed class ScreenReply : System.Net.Http.HttpMessageHandler
    {
        private int _step;
        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage message, System.Threading.CancellationToken ct)
        {
            var body = JsonNode.Parse(await message.Content!.ReadAsStringAsync(ct))!;
            if (++_step == 1) Assert.Equal("computer", body["tools"]![0]!["type"]!.GetValue<string>());
            else
            {
                Assert.Equal(2,_step);
                Assert.Empty(body["tools"]!.AsArray());
                var result = body["input"]![1]!;
                Assert.Equal("call1",result["call_id"]!.GetValue<string>());
                Assert.Equal("data:image/png;base64,YWJj",result["output"]!["image_url"]!.GetValue<string>());
            }
            var output = _step == 1
                ? """{"type":"computer_call","call_id":"call1","actions":[{"type":"screenshot"}],"pending_safety_checks":[]}"""
                : """{"type":"message","content":[{"type":"output_text","text":"Checked"}]}""";
            var data = new JsonObject { ["type"]="response.completed", ["response"]=new JsonObject {
                ["status"]="completed", ["output"]=new JsonArray(JsonNode.Parse(output)),
                ["usage"]=new JsonObject { ["input_tokens"]=12 } } };
            return new(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent("data: "+data.ToJsonString()+"\n\n") };
        }
    }
}

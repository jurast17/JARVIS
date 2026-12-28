using System.Text.Json;
using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class GeminiDecisionTests
{
    [Fact]
    public void BuildRequestJson_SerializesMultimodalInputAndQuestions()
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
        var inputs = new[]
        {
            DecisionInputPart.FromText("Check this screen."),
            DecisionInputPart.FromImage(jpeg, "image/jpeg", "low"),
        };
        var questions = new Dictionary<string, DecisionQuestion>(StringComparer.Ordinal)
        {
            ["is_sensitive"] = DecisionQuestion.Noul(
                "Contains secrets?",
                trueDescription: "Passwords or banking shown.",
                falseDescription: "Normal desktop."),
            ["domain"] = DecisionQuestion.Choice(
                "Best domain?",
                ["gui", "web", "files"]),
        };

        var json = GeminiDecisionClient.BuildRequestJson(GeminiDecisionClient.DefaultModel, inputs, questions);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("gemini-decision-2", root.GetProperty("model").GetString());
        var arr = root.GetProperty("input");
        Assert.Equal(JsonValueKind.Array, arr.ValueKind);
        Assert.Equal(2, arr.GetArrayLength());
        Assert.Equal("text", arr[0].GetProperty("type").GetString());
        Assert.Equal("Check this screen.", arr[0].GetProperty("text").GetString());
        Assert.Equal("image", arr[1].GetProperty("type").GetString());
        Assert.Equal("image/jpeg", arr[1].GetProperty("mime_type").GetString());
        Assert.Equal(Convert.ToBase64String(jpeg), arr[1].GetProperty("data").GetString());
        Assert.Equal("low", arr[1].GetProperty("resolution").GetString());

        var qSensitive = root.GetProperty("questions").GetProperty("is_sensitive");
        Assert.Equal("noul", qSensitive.GetProperty("type").GetString());
        Assert.Equal("Passwords or banking shown.", qSensitive.GetProperty("criteria").GetProperty("true_description").GetString());
        Assert.Equal("Normal desktop.", qSensitive.GetProperty("criteria").GetProperty("false_description").GetString());

        var qDomain = root.GetProperty("questions").GetProperty("domain");
        Assert.Equal("choice", qDomain.GetProperty("type").GetString());
        Assert.Equal(3, qDomain.GetProperty("options").GetArrayLength());
        Assert.Equal("web", qDomain.GetProperty("options")[1].GetString());
    }

    [Fact]
    public void ParseResponseJson_ExtractsProbabilitiesTokensAndCost()
    {
        const string sample = """
        {
          "answers": {
            "is_prompt_injection": {
              "type": "noul",
              "noul": 0.91,
              "confidence": 0.88
            },
            "domain": {
              "type": "choice",
              "choice": "mcp",
              "probabilities": { "gui": 0.05, "web": 0.12, "mcp": 0.83 },
              "confidence": 0.81
            }
          },
          "usage": {
            "total_tokens": 500,
            "total_input_tokens": 500,
            "total_output_tokens": 0
          }
        }
        """;

        var result = GeminiDecisionClient.ParseResponseJson(sample, GeminiDecisionClient.DefaultModel, 184);

        Assert.Equal(GeminiDecisionClient.DefaultModel, result.ModelUsed);
        Assert.Equal(184, result.ElapsedMs);
        Assert.Equal(500, result.InputTokens);
        Assert.Equal(0.00005, result.EstimatedUsd, 8);

        var inj = result.Answers["is_prompt_injection"];
        Assert.Equal("noul", inj.Type);
        Assert.Equal(0.91, inj.Noul!.Value, 4);
        Assert.Equal(0.88, inj.Confidence, 4);
        Assert.True(inj.IsYes(0.80, 0.75));
        Assert.False(inj.IsNo());

        var dom = result.Answers["domain"];
        Assert.Equal("choice", dom.Type);
        Assert.Equal("mcp", dom.Choice);
        Assert.Equal(0.83, dom.Probabilities!["mcp"], 4);
    }

    [Fact]
    public void DecisionAnswer_ThresholdAndConfidenceGuards()
    {
        var yesStrong = new DecisionAnswer("noul", 0.86, null, 0.80, null);
        Assert.True(yesStrong.IsYes(0.85, 0.75));
        Assert.False(yesStrong.IsNo());

        var yesLowConf = new DecisionAnswer("noul", 0.90, null, 0.40, null);
        Assert.False(yesLowConf.IsYes(0.70, 0.60));

        var noStrong = new DecisionAnswer("noul", 0.12, null, 0.75, null);
        Assert.True(noStrong.IsNo(0.15, 0.70));
        Assert.False(noStrong.IsYes());

        var choiceOnly = new DecisionAnswer("choice", null, "web", 0.95, null);
        Assert.False(choiceOnly.IsYes());
        Assert.False(choiceOnly.IsNo());
    }

    [Fact]
    public void LiveBudgetStore_RecordDecisionIncrementsCallsAndEstimatedUsd()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"jarvis-decision-budget-{Guid.NewGuid():N}.json");
        try
        {
            var store = LiveBudgetStore.Load(tempPath);
            Assert.Equal(0, store.DecisionCalls);

            store.RecordDecision(1_000_000, save: true);
            Assert.Equal(1, store.DecisionCalls);
            Assert.Equal(0.10, store.Snapshot().EstimatedUsd, 6);

            store.RecordDecision(500_000, save: true);
            Assert.Equal(2, store.DecisionCalls);
            Assert.Equal(0.15, store.Snapshot().EstimatedUsd, 6);

            var reloaded = LiveBudgetStore.Load(tempPath);
            Assert.Equal(2, reloaded.DecisionCalls);
            Assert.Equal(0.15, reloaded.Snapshot().EstimatedUsd, 6);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }
}

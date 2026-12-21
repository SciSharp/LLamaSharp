using System.Text;
using LLama.Abstractions;
using LLama.Common;
using LLama.Sampling;
using LLama.Native;

namespace LLama.Examples.Examples;

/// <summary>
/// Demonstrates how to control reasoning ON/OFF (--reasoning) and reasoning effort
/// (--reasoning-effort) in LLamaSharp via a custom IHistoryTransform.
///
/// In llama.cpp, these flags live in llama-server's Jinja chat-template layer rather
/// than the core llama.h C API. Replicating the exact system instruction and <think>
/// prefill tokens via IHistoryTransform gives equivalent control in LLamaSharp.
/// </summary>
public class ReasoningControlChatSession
{
    public enum ReasoningEffort
    {
        Off,
        Low,
        High,
        XHigh
    }

    /// <summary>
    /// Formats ChatML prompts with explicit reasoning effort and thinking ON/OFF control.
    /// Defaults match Qwen4's official Jinja chat template; adjust the prefix/tags for
    /// other model families after inspecting model.Metadata["tokenizer.chat_template"].
    /// </summary>
    public sealed class ReasoningHistoryTransform : IHistoryTransform
    {
        private ReasoningEffort? _lastEmittedEffort;

        /// <summary>
        /// Controls whether the assistant turn opens a <think> block (true)
        /// or pre-fills an empty closed block (false) to skip reasoning.
        /// Can be toggled live between turns.
        /// </summary>
        public bool EnableThinking { get; set; }

        /// <summary>
        /// Non-off reasoning effort preserved for when EnableThinking is true.
        /// (Qwen4 supports: Low, High, XHigh.)
        /// </summary>
        public ReasoningEffort Effort { get; }

        /// <summary>
        /// Effective reasoning effort sent to the model (Off when EnableThinking is false).
        /// </summary>
        public ReasoningEffort EffectiveEffort => EnableThinking ? Effort : ReasoningEffort.Off;

        /// <summary>
        /// Opening tag emitted when EnableThinking is true.
        /// Qwen4 uses "<think>"; Qwen3 typically uses "<think>\n".
        /// </summary>
        public string ThinkOpenPrefill { get; }

        /// <summary>
        /// Prefill emitted when EnableThinking is false.
        /// Qwen4 uses "<think></think>"; Qwen3 typically uses "<think>\n\n</think>\n\n".
        /// </summary>
        public string ThinkClosedPrefill { get; }

        /// <summary>
        /// Optional formatter for the effort system instruction so other models
        /// (e.g. GPT-OSS "Reasoning: low") can plug in their expected wording.
        /// </summary>
        public Func<ReasoningEffort, string> EffortInstructionFormatter { get; }

        public ReasoningHistoryTransform(
            bool enableThinking = true,
            ReasoningEffort effort = ReasoningEffort.Low,
            string thinkOpenPrefill = "<think>",
            string thinkClosedPrefill = "<think></think>",
            Func<ReasoningEffort, string>? effortInstructionFormatter = null)
        {
            EnableThinking = enableThinking && effort != ReasoningEffort.Off;
            Effort = effort == ReasoningEffort.Off ? ReasoningEffort.Low : effort;
            ThinkOpenPrefill = thinkOpenPrefill;
            ThinkClosedPrefill = thinkClosedPrefill;
            EffortInstructionFormatter = effortInstructionFormatter ?? FormatQwen4Effort;
        }

        private static string FormatQwen4Effort(ReasoningEffort effort)
        {
            var level = effort switch
            {
                ReasoningEffort.Off => "off",
                ReasoningEffort.Low => "low",
                ReasoningEffort.High => "high",
                ReasoningEffort.XHigh => "xhigh",
                _ => "high"
            };
            return $"Reasoning effort is set to {level}.";
        }

        public string HistoryToText(ChatHistory history)
        {
            var sb = new StringBuilder();

            var effectiveEffort = EffectiveEffort;
            if (_lastEmittedEffort != effectiveEffort)
            {
                // Qwen4 expects the reasoning effort directive in a system turn; re-emit whenever it changes.
                sb.Append("<|im_start|>system\n");
                sb.Append(EffortInstructionFormatter(effectiveEffort));
                sb.Append("<|im_end|>\n");
                _lastEmittedEffort = effectiveEffort;
            }

            foreach (var message in history.Messages)
            {
                var role = message.AuthorRole switch
                {
                    AuthorRole.System => "system",
                    AuthorRole.User => "user",
                    AuthorRole.Assistant => "assistant",
                    _ => message.AuthorRole.ToString().ToLowerInvariant()
                };

                sb.Append("<|im_start|>").Append(role).Append('\n');
                sb.Append(message.Content);
                sb.Append("<|im_end|>\n");
            }

            // Open the assistant turn and either invite reasoning or short-circuit it.
            sb.Append("<|im_start|>assistant\n");
            sb.Append(EnableThinking ? ThinkOpenPrefill : ThinkClosedPrefill);

            return sb.ToString();
        }

        public ChatHistory TextToHistory(AuthorRole role, string text)
        {
            return new ChatHistory([new ChatHistory.Message(role, text)]);
        }

        public IHistoryTransform Clone()
        {
            return new ReasoningHistoryTransform(
                EnableThinking,
                Effort,
                ThinkOpenPrefill,
                ThinkClosedPrefill,
                EffortInstructionFormatter);
        }
    }

    public static async Task Run()
    {
        var modelPath = UserSettings.GetModelPath();

        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.Write("Enable reasoning? [y/n] (default y): ");
        var enableInput = (Console.ReadLine() ?? "").Trim().ToLowerInvariant();
        var enableThinking = enableInput != "n";

        var effort = ReasoningEffort.Low;
        if (enableThinking)
        {
            Console.Write("Reasoning effort [low/high/xhigh] (default low): ");
            effort = (Console.ReadLine() ?? "").Trim().ToLowerInvariant() switch
            {
                "high" => ReasoningEffort.High,
                "xhigh" => ReasoningEffort.XHigh,
                _ => ReasoningEffort.Low
            };
        }

        var parameters = new ModelParams(modelPath)
        {
            ContextSize = 8192,
            GpuLayerCount = 99
        };

        using var model = LLamaWeights.LoadFromFile(parameters);

        using var context = model.CreateContext(parameters);
        var executor = new InteractiveExecutor(context);

        var chatHistory = new ChatHistory();
        chatHistory.AddMessage(AuthorRole.System, "You are a helpful assistant.");

        var reasoningTransform = new ReasoningHistoryTransform(
            enableThinking: enableThinking,
            effort: effort);

        var session = new ChatSession(executor, chatHistory);
        session.WithHistoryTransform(reasoningTransform);
        session.WithOutputTransform(
            new LLamaTransforms.KeywordTextOutputStreamTransform(["<|im_end|>", "<|endoftext|>"], redundancyLength: 5));

        var inferenceParams = new InferenceParams
        {
            MaxTokens = 4096,
            DecodeSpecialTokens = true,
            AntiPrompts = ["<|im_end|>", "<|endoftext|>"],
            SamplingPipeline = new DefaultSamplingPipeline
            {
                Temperature = enableThinking ? 1.0f : 0.7f,
                TopP = enableThinking ? 0.95f : 0.8f,
                TopK = 20
            }
        };

        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine($"Session started (Thinking: {(reasoningTransform.EnableThinking ? "ON" : "OFF")}, Effort: {reasoningTransform.EffectiveEffort}).");
        Console.WriteLine("Commands: /think on | /think off | /template | exit");

        while (true)
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write("\nUser> ");
            var userInput = Console.ReadLine();

            if (string.IsNullOrWhiteSpace(userInput))
                continue;

            if (userInput.Equals("exit", StringComparison.OrdinalIgnoreCase))
                break;

            if (userInput.Equals("/think on", StringComparison.OrdinalIgnoreCase))
            {
                reasoningTransform.EnableThinking = true;
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"Thinking enabled (Effort: {reasoningTransform.EffectiveEffort}) for subsequent turns.");
                continue;
            }

            if (userInput.Equals("/think off", StringComparison.OrdinalIgnoreCase))
            {
                reasoningTransform.EnableThinking = false;
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("Thinking disabled (Effort: Off, <think></think> prefill) for subsequent turns.");
                continue;
            }

            if (userInput.Equals("/template", StringComparison.OrdinalIgnoreCase))
            {
                Console.ForegroundColor = ConsoleColor.DarkCyan;
                Console.WriteLine(
                    model.Metadata.TryGetValue("tokenizer.chat_template", out var jinja)
                        ? jinja
                        : "(No tokenizer.chat_template metadata found in this GGUF.)");
                continue;
            }

            // Visually separate reasoning tokens from the final answer in the console.
            var inThinkBlock = reasoningTransform.EnableThinking;
            Console.ForegroundColor = inThinkBlock ? ConsoleColor.DarkGray : ConsoleColor.White;
            Console.Write(inThinkBlock ? "Assistant (thinking)> " : "Assistant> ");

            var buffer = new StringBuilder();
            await foreach (var text in session.ChatAsync(
                new ChatHistory.Message(AuthorRole.User, userInput),
                inferenceParams))
            {
                if (inThinkBlock)
                {
                    buffer.Append(text);
                    var current = buffer.ToString();
                    var closeIndex = current.IndexOf("</think>", StringComparison.Ordinal);

                    if (closeIndex >= 0)
                    {
                        var remainingThought = current[..closeIndex];
                        var afterTag = current[(closeIndex + "</think>".Length)..].TrimStart('\r', '\n');

                        Console.Write(remainingThought);
                        Console.WriteLine();
                        Console.ForegroundColor = ConsoleColor.White;
                        Console.Write("Assistant> ");
                        Console.Write(afterTag);

                        inThinkBlock = false;
                        buffer.Clear();
                    }
                    else if (buffer.Length > "</think>".Length)
                    {
                        // Flush safe prefix while keeping tail in case "</think>" spans chunks.
                        var flushLen = buffer.Length - "</think>".Length;
                        Console.Write(current[..flushLen]);
                        buffer.Remove(0, flushLen);
                    }
                }
                else
                {
                    Console.Write(text);
                }
            }

            if (buffer.Length > 0)
            {
                Console.Write(buffer.ToString());
            }

            Console.WriteLine();
        }
    }
}
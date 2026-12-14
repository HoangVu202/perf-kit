using System.Text;

namespace PerfKit.Cli.Agent
{
    /// <summary>
    /// Accumulates the streamed answers of one panel conversation (initial run plus follow-ups). Not thread-safe: feed it from one thread.
    /// <see cref="Text"/> is the live view (everything Claude said); <see cref="SavedText"/> is what goes to the .md file:
    /// per successful run the follow-up header and only the final answer.
    /// </summary>
    public sealed class ClaudeConversation
    {
        readonly StringBuilder text = new();
        readonly StringBuilder saved = new();
        string runPrefix = "";
        string lastTurn = "";
        bool runHadText;

        public string Text => text.ToString();
        /// <summary>Header(s) plus final answer(s) of the successful runs only.</summary>
        public string SavedText => saved.ToString();
        public string? SessionId { get; private set; }
        /// <summary>True after a Done(IsError=false) of the current run.</summary>
        public bool RunSucceeded { get; private set; }
        public string? RunError { get; private set; }

        /// <summary>Continues an earlier conversation: its saved answer is shown and kept, follow-ups resume <paramref name="sessionId"/>.</summary>
        public void Attach(string sessionId, string savedText)
        {
            SessionId = sessionId;
            text.Clear().Append(savedText);
            saved.Clear().Append(savedText);
        }

        /// <summary>Starts a run: separator when there is earlier content, and the follow-up question as a header.</summary>
        public void BeginRun(string? question = null)
        {
            RunSucceeded = false;
            RunError = null;
            runHadText = false;
            lastTurn = "";
            var header = string.IsNullOrWhiteSpace(question) ? "" : "Bạn hỏi: " + question.Trim() + "\n\n";
            if (text.Length > 0) text.Append(ClaudeAnalysisWorkflow.Separator);
            text.Append(header);
            runPrefix = (saved.Length > 0 ? ClaudeAnalysisWorkflow.Separator : "") + header;
        }

        /// <summary>Applies an event; returns the text that was appended to the live view (empty when none).</summary>
        public string Apply(ClaudeEvent ev)
        {
            switch (ev)
            {
                case Init i:
                    SessionId = i.SessionId;
                    return "";
                case Text t:
                    var gap = runHadText ? "\n\n" : "";
                    runHadText = true;
                    lastTurn = t.Delta;
                    text.Append(gap);
                    text.Append(t.Delta);
                    return gap + t.Delta;
                case Done d when d.IsError:
                    RunError = string.IsNullOrWhiteSpace(d.FinalText) ? "Claude báo lỗi." : d.FinalText;
                    return "";
                case Done d:
                    RunSucceeded = true;
                    var answer = !string.IsNullOrWhiteSpace(d.FinalText) ? d.FinalText! : lastTurn;
                    saved.Append(runPrefix).Append(answer);
                    if (!runHadText && !string.IsNullOrEmpty(d.FinalText)) { text.Append(d.FinalText); return d.FinalText; }
                    return "";
                default:
                    return "";
            }
        }
    }
}

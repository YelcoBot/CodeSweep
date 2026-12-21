namespace YelcoBot.CodeSweep.Domain.Services.Whitespace
{
    /// <summary>A file line: absolute position, text without the line break, and the line break ("" on the last one).</summary>
    public sealed class TextLineInfo
    {
        public TextLineInfo(int start, string text, string lineBreak)
        {
            Start = start;
            Text = text;
            LineBreak = lineBreak;
        }

        public int Start { get; }

        public string Text { get; }

        public string LineBreak { get; }

        public int LengthIncludingLineBreak => Text.Length + LineBreak.Length;

        public bool IsBlank => string.IsNullOrWhiteSpace(Text);
    }
}

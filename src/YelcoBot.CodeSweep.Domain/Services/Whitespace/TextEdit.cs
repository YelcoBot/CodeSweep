namespace YelcoBot.CodeSweep.Domain.Services.Whitespace
{
    /// <summary>Replacement of <see cref="Length"/> characters from <see cref="Start"/> with <see cref="NewText"/>.</summary>
    public sealed class TextEdit
    {
        public TextEdit(int start, int length, string newText)
        {
            Start = start;
            Length = length;
            NewText = newText;
        }

        public int Start { get; }

        public int Length { get; }

        public string NewText { get; }
    }
}

namespace KeyBump;

/// <summary>Input KeyBump refuses, its message what the user reads: exit 2.</summary>
internal sealed class KeyBumpException : Exception
{
    public KeyBumpException()
    {
    }

    public KeyBumpException(string message)
        : base(message)
    {
    }

    public KeyBumpException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

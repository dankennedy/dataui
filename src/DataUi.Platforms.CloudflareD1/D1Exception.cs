using System.Data.Common;

namespace DataUi.Platforms.CloudflareD1;

/// <summary>A refusal or failure from Cloudflare's API, or from signing in to it.</summary>
public sealed class D1Exception : DbException
{
    public D1Exception(string message, bool isAuthenticationFailure = false)
        : base(message) => IsAuthenticationFailure = isAuthenticationFailure;

    public D1Exception(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public D1Exception()
    {
    }

    public D1Exception(string message)
        : base(message)
    {
    }

    /// <summary>The credential was rejected, so the request was not run.</summary>
    public bool IsAuthenticationFailure { get; }
}

namespace Molim.Core.Lookup;

/// <summary>A lookup at OMDb or TMDb failed. The message never holds an API key.</summary>
public class LookupException(string message) : Exception(message);

/// <summary>The API key is missing, or the service refused it.</summary>
public sealed class LookupAuthException(string message) : LookupException(message);

/// <summary>The key has used up its lookups for the day. A free OMDb key has 1,000.</summary>
public sealed class LookupLimitException(string message) : LookupException(message);

/// <summary>The service has no such title.</summary>
public sealed class LookupNotFoundException(string message) : LookupException(message);

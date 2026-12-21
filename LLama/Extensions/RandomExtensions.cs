using System;

namespace LLama.Extensions;

internal static class RandomExtensions
{
    [ThreadStatic] private static Random? _threadRandom;

    public static Random Shared
    {
        get
        {
            _threadRandom ??= GetThreadRandom();
            return _threadRandom;
        }
    }

    private static Random GetThreadRandom()
    {
#if NET6_0_OR_GREATER
        return Random.Shared;
#else
        return new Random();
#endif
    }
}
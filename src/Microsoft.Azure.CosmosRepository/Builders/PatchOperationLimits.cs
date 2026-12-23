// Copyright (c) David Pine. All rights reserved.
// Licensed under the MIT License.

namespace Microsoft.Azure.CosmosRepository.Builders;

internal static class PatchOperationLimits
{
    internal const int MaxOperationsPerPatch = 10;

    internal const int MaxOperationsPerBatch = 100;

    internal const int MaxOperationsPerUpdate = MaxOperationsPerPatch * MaxOperationsPerBatch;

    internal static void ThrowIfExceeded(int count, string paramName)
    {
        if (count > MaxOperationsPerUpdate)
        {
            throw new ArgumentException(
                $"A patch update supports at most {MaxOperationsPerUpdate} operations " +
                $"({MaxOperationsPerBatch} transactional batch operations of {MaxOperationsPerPatch} patch operations each), " +
                $"but {count} were supplied.",
                paramName);
        }
    }
}

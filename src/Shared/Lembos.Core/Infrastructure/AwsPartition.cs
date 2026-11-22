namespace Lembos.Core.Infrastructure;

/// <summary>Which of AWS's separate clouds an account is in, and a credential was issued in (ADR011).</summary>
/// <remarks>
/// A partition is not an endpoint. GovCloud and China use AWS's own endpoints for their regions, with every check on.
/// What differs is that a key from one partition is not accepted in another, and that STS is asked inside the
/// partition. Only an emulator has an endpoint of its own.
/// </remarks>
public enum AwsPartition
{
    /// <summary>The commercial regions — <c>aws</c>.</summary>
    Aws = 1,

    /// <summary>AWS GovCloud (US) — <c>aws-us-gov</c>.</summary>
    AwsUsGov = 2,

    /// <summary>The China regions — <c>aws-cn</c>.</summary>
    AwsCn = 3
}

/// <summary>What each partition is called by AWS, and where its STS answers.</summary>
public static class AwsPartitions
{
    /// <summary>The partition as an ARN writes it.</summary>
    public static string Token(this AwsPartition partition) => partition switch
    {
        AwsPartition.Aws => "aws",
        AwsPartition.AwsUsGov => "aws-us-gov",
        AwsPartition.AwsCn => "aws-cn",
        _ => throw new ArgumentOutOfRangeException(nameof(partition), partition, null)
    };

    /// <summary>
    /// The region a client signs for when nothing more specific names one: the region STS is asked in, and a group's
    /// region when its slot names none.
    /// </summary>
    public static string DefaultRegion(this AwsPartition partition) => partition switch
    {
        AwsPartition.Aws => "us-east-1",
        AwsPartition.AwsUsGov => "us-gov-west-1",
        AwsPartition.AwsCn => "cn-north-1",
        _ => throw new ArgumentOutOfRangeException(nameof(partition), partition, null)
    };

    /// <summary>Where STS answers in the partition. A credential's own check asks there.</summary>
    public static string StsUrl(this AwsPartition partition) => partition switch
    {
        AwsPartition.Aws => "https://sts.amazonaws.com",
        AwsPartition.AwsUsGov => "https://sts.us-gov-west-1.amazonaws.com",
        AwsPartition.AwsCn => "https://sts.cn-north-1.amazonaws.com.cn",
        _ => throw new ArgumentOutOfRangeException(nameof(partition), partition, null)
    };

    /// <summary>A partition by its name here or AWS's own token — <c>AwsUsGov</c> or <c>aws-us-gov</c>.</summary>
    public static bool TryParse(string? value, out AwsPartition partition)
    {
        foreach (var candidate in Enum.GetValues<AwsPartition>())
        {
            if (string.Equals(value?.Trim(), candidate.ToString(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(value?.Trim(), candidate.Token(), StringComparison.Ordinal))
            {
                partition = candidate;
                return true;
            }
        }

        partition = default;
        return false;
    }

    /// <summary>Every partition, as AWS writes it. A refusal lists these.</summary>
    public static string Accepted => string.Join(", ", Enum.GetValues<AwsPartition>().Select(each => each.Token()));
}

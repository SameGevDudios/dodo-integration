namespace DodoReportDelivery.Domain.Enums;

public enum DeliveryChannel
{
    Email = 1,
    Bitrix24 = 2
}

public enum DeliveryRunStatus
{
    Processing = 0,
    Succeeded = 1,
    PartialFailure = 2,
    Failed = 3,
    Ignored = 4,
    DuplicateSkipped = 5
}

public enum DeliveryAttemptStatus
{
    Accepted = 1,
    Failed = 2,
    SkippedDuplicate = 3
}

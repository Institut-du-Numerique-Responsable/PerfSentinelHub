namespace PerfSentinelHub.Recaps;

// One day of a period: how many detections it recorded and the exposure (traces analyzed, or any
// denominator) they were counted against.
public readonly record struct DayCount(long Count, double Exposure);

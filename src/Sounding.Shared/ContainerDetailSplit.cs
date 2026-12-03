namespace Sounding.Shared;

// Each sample keeps what is charted over time; the rest is only shown as it is now, stored on the container's row
// (latest) and merged back when the container is read.
public static class ContainerDetailSplit
{
    public static ContainerDetail PerSample(ContainerDetail d) => d with
    {
        Cpuset = null, TasksLimit = null, MemoryEvents = null, GpuMemoryPeakBytes = null, LargestPaths = null, FileCount = null,
        GpuKernels = null, GpuAllocationFailures = null, Mounts = null, DiskGrowthBytesPerHour = null, DiskFreeBytes = null,
        OpenFilesUncounted = null, DeletedFiles = null, GrowingPaths = null, LargestFiles = null, RecentLogs = null,
    };

    public static ContainerDetail Latest(ContainerDetail d) => new(
        Pressure: null, Throttling: null, d.Cpuset, Tasks: null, d.TasksLimit, Memory: null, d.MemoryEvents, IoDevices: [], Gpus: [], d.GpuMemoryPeakBytes,
        LargestPaths: d.LargestPaths, FileCount: d.FileCount, GpuKernels: d.GpuKernels, GpuAllocationFailures: d.GpuAllocationFailures,
        Mounts: d.Mounts, DiskGrowthBytesPerHour: d.DiskGrowthBytesPerHour, DiskFreeBytes: d.DiskFreeBytes, OpenFilesUncounted: d.OpenFilesUncounted,
        DeletedFiles: d.DeletedFiles, GrowingPaths: d.GrowingPaths, LargestFiles: d.LargestFiles, RecentLogs: d.RecentLogs);
}

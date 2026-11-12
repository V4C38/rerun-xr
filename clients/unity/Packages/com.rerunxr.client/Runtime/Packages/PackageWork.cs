#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
namespace RerunXR.Client.Packages
{
    /// <summary>Continue bounded package work on its existing worker; never run it on a presentation context.</summary>
    internal static class PackageWork
    {
        static bool IsWorker=>Thread.CurrentThread.IsThreadPoolThread&&SynchronizationContext.Current==null;
        public static Task Run(Action work,CancellationToken cancellation)
        {
            if(!IsWorker)return Task.Run(work,cancellation);
            cancellation.ThrowIfCancellationRequested();work();return Task.CompletedTask;
        }
        public static Task<T> Run<T>(Func<T> work,CancellationToken cancellation)
        {
            if(!IsWorker)return Task.Run(work,cancellation);
            cancellation.ThrowIfCancellationRequested();return Task.FromResult(work());
        }
    }
}

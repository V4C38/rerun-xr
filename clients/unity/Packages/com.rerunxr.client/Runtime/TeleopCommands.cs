#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace RerunXR.Client
{
    /// <summary>One normal delivery, one latest velocity and one priority Stop delivery. Never queues frame tasks.</summary>
    public sealed class TeleopCommands
    {
        public sealed class Command
        {
            public bool Stop {get;}
            public double[] Linear {get;}
            public double[] Angular {get;}
            internal Command(bool stop,double[] linear,double[] angular){Stop=stop;Linear=linear;Angular=angular;}
        }
        readonly object gate=new object();
        readonly Func<Command,CancellationToken,Task> deliver;
        readonly Action<Exception> failed;
        Command? latest;
        Task? pump,priorityStop;
        bool stop,connected;
        public int PendingCount {get{lock(gate)return (latest==null?0:1)+(stop?1:0);}}
        public TeleopCommands(Func<Command,CancellationToken,Task> send,Action<Exception> error){deliver=send??throw new ArgumentNullException(nameof(send));failed=error??throw new ArgumentNullException(nameof(error));}
        public void SetConnected(bool value)
        {
            lock(gate){if(connected&&!value){latest=null;stop=true;}connected=value;}
        }
        public void Twist(double[] linear,double[] angular)
        {
            if(linear==null||angular==null||linear.Length!=3||angular.Length!=3)throw new ArgumentException("Velocities need three components");
            for(var i=0;i<3;i++)if(double.IsNaN(linear[i])||double.IsInfinity(linear[i])||double.IsNaN(angular[i])||double.IsInfinity(angular[i]))throw new ArgumentException("Velocities must be finite");
            lock(gate){if(!connected)throw new InvalidOperationException("DimOS unavailable");latest=new Command(false,(double[])linear.Clone(),(double[])angular.Clone());}
        }
        public void Stop(){lock(gate){latest=null;stop=true;}}
        /// <summary>Call on the session owner. The delegate awaits the matching delivery response.</summary>
        public Task PumpAsync(CancellationToken cancellation)
        {
            lock(gate)
            {
                if(pump!=null&&!pump.IsCompleted)
                {
                    if(stop&&connected&&(priorityStop==null||priorityStop.IsCompleted)){stop=false;return priorityStop=DeliverPriorityStopAsync(cancellation);}
                    return priorityStop!=null&&!priorityStop.IsCompleted?priorityStop:pump;
                }
                if(priorityStop!=null&&!priorityStop.IsCompleted)return priorityStop;
                return pump=RunAsync(cancellation);
            }
        }
        async Task DeliverPriorityStopAsync(CancellationToken cancellation)
        {
            try {await deliver(new Command(true,Array.Empty<double>(),Array.Empty<double>()),cancellation);}
            catch(Exception error){lock(gate){latest=null;}failed(error);}
        }
        async Task RunAsync(CancellationToken cancellation)
        {
            while(!cancellation.IsCancellationRequested)
            {
                Command command;
                lock(gate)
                {
                    if(!connected||(priorityStop!=null&&!priorityStop.IsCompleted))return;
                    if(stop){command=new Command(true,Array.Empty<double>(),Array.Empty<double>());stop=false;}
                    else if(latest!=null){command=latest;latest=null;}
                    else return;
                }
                try {await deliver(command,cancellation);}
                catch(Exception error)
                {
                    lock(gate){latest=null;if(!command.Stop&&(priorityStop==null||priorityStop.IsCompleted))stop=true;}
                    failed(error);
                    if(command.Stop||cancellation.IsCancellationRequested)return;
                }
            }
        }
    }
}

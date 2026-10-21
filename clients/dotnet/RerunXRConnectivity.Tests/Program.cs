if(args.Length>0&&args[0]=="--host")await HostProof.Run(args.Skip(1).ToArray());else await ConnectivityChecks.Run(args);

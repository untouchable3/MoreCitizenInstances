using System;
using System.IO;
using System.Reflection;

internal static class RunDualPoolSelfTest
{
    private static int Main(string[] args)
    {
        if (args.Length != 3)
        {
            Console.Error.WriteLine("Usage: RunDualPoolSelfTest <mod DLL> <game managed directory> <Harmony directory>");
            return 2;
        }

        string managedDirectory = Path.GetFullPath(args[1]);
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs request)
        {
            string name = new AssemblyName(request.Name).Name;
            foreach (string dir in new string[] { managedDirectory, Path.GetDirectoryName(args[0]), args[2] })
            {
                string path = Path.Combine(dir, name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };

        try
        {
            Assembly mod = Assembly.LoadFrom(Path.GetFullPath(args[0]));
            Type experiment = mod.GetType("MoreCitizenInstances.DualPoolExperiment", true);
            MethodInfo run = experiment.GetMethod("RunSelfTest", BindingFlags.Static | BindingFlags.NonPublic);
            Console.WriteLine(run.Invoke(null, null));
            MethodInfo runExact = experiment.GetMethod("RunExactIdSelfTest", BindingFlags.Static | BindingFlags.NonPublic);
            Console.WriteLine(runExact.Invoke(null, null));
            Assembly.GetExecutingAssembly().GetType("RuntimeHookCases", true)
                .GetMethod("Run", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { mod });
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.GetBaseException());
            return 1;
        }
    }
}

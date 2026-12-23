using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace BaseDeck.Install;

/// <summary>
/// The two Windows Runtime calls the Store version needs, made directly: .NET's own way brings a 25 MB library along.
/// The numbers are the methods' places in the interfaces of windows.applicationmodel.h (Windows SDK 10.0.26100), after the six
/// that every one of them starts with. Only used when the app runs as a Store package.
/// </summary>
internal sealed class WinRtStartupTask(string taskId) : IStartupTask
{
    private static readonly Guid IStartupTaskStatics = new("ee5b60bd-a148-41a7-b26e-e8b88a1e62f8"), IAppInstanceStatics = new("9d11e77f-9ea6-47af-a6ec-46784c5ba254"),
        IAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    private const int StaticsGetAsync = 7;                                          // IStartupTaskStatics
    private const int TaskRequestEnableAsync = 6, TaskDisable = 7, TaskGetState = 8; // IStartupTask
    private const int OperationGetResults = 8;                                      // IAsyncOperation<T>
    private const int InfoGetStatus = 7, InfoGetErrorCode = 8;                      // IAsyncInfo
    private const int StaticsGetActivatedEventArgs = 7;                             // IAppInstanceStatics
    private const int ArgsGetKind = 6;                                              // IActivatedEventArgs
    private const int KindStartupTask = 1020;

    public Task<StartupState> StateAsync() => With(async task => { await Task.CompletedTask; return (StartupState)Number(task, TaskGetState); });

    public Task<StartupState> EnableAsync() => With(async task =>
    {
        IntPtr operation = Pointer(task, TaskRequestEnableAsync);
        try
        {
            await Finished(operation);
            return (StartupState)Number(operation, OperationGetResults);
        }
        finally { Release(operation); }
    });

    public Task DisableAsync() => With(async task => { await Task.CompletedTask; Check(Call(task, TaskDisable)); return StartupState.Disabled; });

    private async Task<StartupState> With(Func<IntPtr, Task<StartupState>> action)
    {
        IntPtr operation = Begin(taskId), task = IntPtr.Zero;
        try
        {
            await Finished(operation);
            task = Pointer(operation, OperationGetResults);
            if (task == IntPtr.Zero) throw new IOException("Windows doesn't know this app's startup task.");
            return await action(task);
        }
        finally
        {
            Release(task);
            Release(operation);
        }
    }

    /// <summary>Did Windows start this Store app at sign-in?</summary>
    public static bool StartedAtSignIn()
    {
        IntPtr statics = IntPtr.Zero, args = IntPtr.Zero;
        try
        {
            statics = Factory("Windows.ApplicationModel.AppInstance", IAppInstanceStatics);
            args = Pointer(statics, StaticsGetActivatedEventArgs);
            return args != IntPtr.Zero && Number(args, ArgsGetKind) == KindStartupTask;
        }
        catch (Exception e) when (e is COMException or IOException) { App.Log(e); return false; } // then it opens its window: visible, and harmless
        finally { Release(args); Release(statics); }
    }

    private static unsafe IntPtr Begin(string taskId)
    {
        IntPtr statics = Factory("Windows.ApplicationModel.StartupTask", IStartupTaskStatics), id = IntPtr.Zero, operation;
        try
        {
            Check(WindowsCreateString(taskId, taskId.Length, out id));
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Method(statics, StaticsGetAsync))(statics, id, &operation));
            return operation;
        }
        finally { _ = WindowsDeleteString(id); Release(statics); }
    }

    /// <summary>Waits for an IAsyncOperation. Asking a few times is simpler than a call back into .NET, and it is done within milliseconds.</summary>
    private static async Task Finished(IntPtr operation)
    {
        Check(Marshal.QueryInterface(operation, in IAsyncInfo, out IntPtr info));
        try
        {
            for (var clock = System.Diagnostics.Stopwatch.StartNew(); ; await Task.Delay(15))
            {
                switch (Number(info, InfoGetStatus))
                {
                    case 1: return;
                    case 2: throw new IOException("Windows cancelled it.");
                    case 3: Check(Number(info, InfoGetErrorCode)); throw new IOException("Windows reported an error.");
                }
                if (clock.Elapsed > TimeSpan.FromSeconds(10)) throw new IOException("Windows didn't answer.");
            }
        }
        finally { Release(info); }
    }

    private static IntPtr Factory(string className, Guid iid)
    {
        Check(WindowsCreateString(className, className.Length, out var name));
        try { Check(RoGetActivationFactory(name, in iid, out var factory)); return factory; }
        finally { _ = WindowsDeleteString(name); }
    }

    private static unsafe void* Method(IntPtr o, int place) => (*(void***)o)[place];
    private static unsafe int Call(IntPtr o, int place) => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Method(o, place))(o);
    private static unsafe int Number(IntPtr o, int place) { int value; Check(((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Method(o, place))(o, &value)); return value; }
    private static unsafe IntPtr Pointer(IntPtr o, int place) { IntPtr value; Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Method(o, place))(o, &value)); return value; }
    private static void Release(IntPtr o) { if (o != IntPtr.Zero) Marshal.Release(o); }
    /// <summary>Always the same kind of exception: .NET makes many different ones out of these codes, and one that isn't expected would end the app at its start.</summary>
    internal static void Check(int hr) { if (hr < 0) throw new COMException(Marshal.GetExceptionForHR(hr)?.Message ?? "Windows reported an error.", hr); }

    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr className, in Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string text, int length, out IntPtr hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
}

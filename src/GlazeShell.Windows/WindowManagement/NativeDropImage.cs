using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace GlazeShell.Windows.WindowManagement;

internal sealed class NativeDropImage : IDisposable
{
    private static readonly Guid ClassId = new("4657278A-411B-11D2-839A-00C04FD918D0");
    private IDropTargetHelper? _helper;

    private NativeDropImage(IDropTargetHelper helper) => _helper = helper;

    internal static NativeDropImage? TryEnter(nint window, IDataObject data, NativeFileDragHover.ScreenPoint position, uint effect)
    {
        if (window == 0) return null;
        object? instance = null;
        try
        {
            instance = Activator.CreateInstance(Type.GetTypeFromCLSID(ClassId, throwOnError: true)!);
            if (instance is not IDropTargetHelper helper || helper.DragEnter(window, data, ref position, effect) < 0)
                return null;
            _ = helper.Show(false);
            instance = null;
            return new NativeDropImage(helper);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: native drag image unavailable. {exception.GetType().Name}");
            return null;
        }
        finally
        {
            if (instance is not null && Marshal.IsComObject(instance)) _ = Marshal.ReleaseComObject(instance);
        }
    }

    internal void Update(NativeFileDragHover.ScreenPoint position, uint effect)
    {
        try
        {
            _ = _helper?.DragOver(ref position, effect);
            _ = _helper?.Show(false);
        }
        catch (COMException) { }
    }

    internal void Complete(IDataObject data, NativeFileDragHover.ScreenPoint position)
    {
        var helper = _helper;
        _helper = null;
        if (helper is null) return;
        try { _ = helper.Drop(data, ref position, 0); }
        catch (COMException) { }
        finally { _ = Marshal.ReleaseComObject(helper); }
    }

    public void Dispose()
    {
        var helper = _helper;
        _helper = null;
        if (helper is null) return;
        try
        {
            _ = helper.Show(true);
            _ = helper.DragLeave();
        }
        catch (COMException) { }
        finally { _ = Marshal.ReleaseComObject(helper); }
    }

    [ComImport, Guid("4657278B-411B-11D2-839A-00C04FD918D0")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTargetHelper
    {
        [PreserveSig] int DragEnter(nint window, [MarshalAs(UnmanagedType.Interface)] IDataObject data,
            ref NativeFileDragHover.ScreenPoint position, uint effect);
        [PreserveSig] int DragLeave();
        [PreserveSig] int DragOver(ref NativeFileDragHover.ScreenPoint position, uint effect);
        [PreserveSig] int Drop([MarshalAs(UnmanagedType.Interface)] IDataObject data,
            ref NativeFileDragHover.ScreenPoint position, uint effect);
        [PreserveSig] int Show([MarshalAs(UnmanagedType.Bool)] bool show);
    }
}

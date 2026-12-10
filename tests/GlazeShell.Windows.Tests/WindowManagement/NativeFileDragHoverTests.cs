using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
public sealed class NativeFileDragHoverTests
{
    [TestMethod]
    public async Task NativeOleTargetRegistersAndRevokesForAnArtworkWindow()
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var window = User32.CreateWindowExW(0, "Static", "Glaze native drag test",
                0, 0, 0, 10, 10, 0, 0, 0, 0);
            try
            {
                Assert.AreNotEqual(nint.Zero, window);
                using (var hover = new NativeFileDragHover(window, _ => { }))
                    Assert.IsTrue(hover.IsRegistered);
                using (var next = new NativeFileDragHover(window, _ => { }))
                    Assert.IsTrue(next.IsRegistered);
                completed.SetResult();
            }
            catch (Exception exception) { completed.SetException(exception); }
            finally
            {
                if (window != 0) _ = User32.DestroyWindow(window);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [TestMethod]
    public void CopyOnlyPayloadIsReadOnlyOnAcceptedDropAndDeliversEveryPath()
    {
        var paths = new[] { @"C:\Документы\test.txt", @"C:\Документы\папка" };
        var data = new FileDropData(paths);
        var notifications = new List<bool>();
        var drops = new List<IReadOnlyList<string>>();
        var target = new NativeFileDragHover.DropTarget(notifications.Add, (x, y) => x == 10 && y == 20,
            (_, _, accepted) => { drops.Add(accepted); return true; });
        var overBin = new NativeFileDragHover.ScreenPoint { X = 10, Y = 20 };

        uint effect = 1;
        target.DragEnter(data, 0, default, ref effect);
        Assert.AreEqual(0u, effect);
        effect = 1;
        target.DragOver(0, overBin, ref effect);
        Assert.AreEqual(1u, effect);
        Assert.AreEqual(0, data.Reads);
        Assert.IsEmpty(drops);
        effect = 1;
        target.Drop(data, 0, overBin, ref effect);
        Assert.AreEqual(1u, effect);
        Assert.AreEqual(1, data.Reads);
        Assert.HasCount(1, drops);
        CollectionAssert.AreEqual(paths, drops[0].ToArray());
        Assert.HasCount(2, notifications);
        Assert.IsTrue(notifications[0]);
        Assert.IsFalse(notifications[1]);
    }

    [TestMethod]
    public void LeaveWrongTargetAndMoveOnlyNeverFetchDataOrDeliverDrop()
    {
        var data = new FileDropData([@"C:\temp\file.txt"]);
        var drops = 0;
        var target = new NativeFileDragHover.DropTarget(_ => { }, (x, _) => x == 10,
            (_, _, _) => { drops++; return true; });
        var overBin = new NativeFileDragHover.ScreenPoint { X = 10 };

        uint effect = 1;
        target.DragEnter(data, 0, overBin, ref effect);
        target.DragLeave();
        effect = 1;
        target.Drop(data, 0, overBin, ref effect);
        Assert.AreEqual(0u, effect);

        effect = 1;
        target.DragEnter(data, 0, overBin, ref effect);
        target.Drop(data, 0, default, ref effect);
        Assert.AreEqual(0u, effect);

        effect = 2;
        target.DragEnter(data, 0, overBin, ref effect);
        Assert.AreEqual(0u, effect);
        effect = 2;
        target.Drop(data, 0, overBin, ref effect);
        Assert.AreEqual(0u, effect);
        Assert.AreEqual(0, drops);
        Assert.AreEqual(0, data.Reads);
    }

    [TestMethod]
    public void NativeCaptionIsSuppressedAndClearsWithoutChangingCopyEffect()
    {
        const string caption = "Переместить в корзину";
        var data = new FileDropData([@"C:\temp\file.txt"]);
        var target = new NativeFileDragHover.DropTarget(_ => { }, (x, _) => x == 10,
            (_, _, _) => true, caption);
        var overBin = new NativeFileDragHover.ScreenPoint { X = 10 };
        uint effect = 1u | 2u;
        target.DragEnter(data, 0, overBin, ref effect);
        Assert.AreEqual(1u, effect);
        Assert.HasCount(1, data.Captions);
        Assert.AreEqual((8, string.Empty), data.Captions[0]);

        effect = 1u | 2u;
        target.DragOver(0, overBin, ref effect);
        Assert.AreEqual(1u, effect);
        Assert.HasCount(1, data.Captions);

        target.DragOver(0, default, ref effect);
        Assert.AreEqual(0u, effect);
        Assert.HasCount(2, data.Captions);
        Assert.AreEqual((-1, string.Empty), data.Captions[1]);

        effect = 1u;
        target.DragOver(0, overBin, ref effect);
        target.DragLeave();
        Assert.HasCount(4, data.Captions);
        Assert.AreEqual((-1, string.Empty), data.Captions[3]);
        Assert.AreEqual(0, data.Reads);
    }

    [TestMethod]
    public void AcceptedRecycleDropKeepsNativeCaptionSuppressedUntilTheDragEnds()
    {
        var data = new FileDropData([@"C:\temp\file.txt"]);
        var target = new NativeFileDragHover.DropTarget(_ => { }, (_, _) => true,
            (_, _, _) => true, "Переместить в корзину");
        uint effect = 1u;

        target.DragEnter(data, 0, default, ref effect);
        target.Drop(data, 0, default, ref effect);

        Assert.AreEqual(1u, effect);
        Assert.HasCount(1, data.Captions);
        Assert.AreEqual((8, string.Empty), data.Captions[0]);
    }

    private sealed class FileDropData(string[] paths) : IDataObject
    {
        public int Reads { get; private set; }
        public List<(int Image, string Caption)> Captions { get; } = [];

        public int QueryGetData(ref FORMATETC format) =>
            format.cfFormat == 15 && format.tymed == TYMED.TYMED_HGLOBAL ? 0 : unchecked((int)0x80040064);

        public void GetData(ref FORMATETC format, out STGMEDIUM medium)
        {
            Reads++;
            var names = Encoding.Unicode.GetBytes(string.Join('\0', paths) + "\0\0");
            var memory = Marshal.AllocHGlobal(20 + names.Length);
            Marshal.Copy(new byte[20], 0, memory, 20);
            Marshal.WriteInt32(memory, 0, 20);
            Marshal.WriteInt32(memory, 16, 1);
            Marshal.Copy(names, 0, memory + 20, names.Length);
            medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = memory };
        }

        public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new NotSupportedException();
        public int GetCanonicalFormatEtc(ref FORMATETC input, out FORMATETC output) => throw new NotSupportedException();
        public void SetData(ref FORMATETC format, ref STGMEDIUM medium, bool release)
        {
            var memory = GlobalLock(medium.unionmember);
            if (memory == 0) throw new InvalidOperationException("Could not read the shell drag caption.");
            try { Captions.Add((Marshal.ReadInt32(memory), Marshal.PtrToStringUni(memory + 4) ?? string.Empty)); }
            finally { _ = GlobalUnlock(medium.unionmember); }
            if (release) ReleaseStgMedium(ref medium);
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern nint GlobalLock(nint memory);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalUnlock(nint memory);
        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern void ReleaseStgMedium(ref STGMEDIUM storage);
        public IEnumFORMATETC EnumFormatEtc(DATADIR direction) => throw new NotSupportedException();
        public int DAdvise(ref FORMATETC format, ADVF flags, IAdviseSink sink, out int connection) => throw new NotSupportedException();
        public void DUnadvise(int connection) => throw new NotSupportedException();
        public int EnumDAdvise(out IEnumSTATDATA data) => throw new NotSupportedException();
    }
}

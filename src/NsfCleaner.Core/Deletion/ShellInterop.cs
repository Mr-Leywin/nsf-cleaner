using System.Runtime.InteropServices;

namespace NsfCleaner.Core.Deletion;

/// <summary>Shell COM interfaces for <c>IFileOperation</c> (Windows Vista+), declared in vtable order.</summary>
internal static class ShellInterop
{
    public static readonly Guid FileOperationClassId = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    public static readonly Guid ShellItemInterfaceId = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    public const uint SigdnFileSystemPath = 0x8005_8000;

    // FILEOP_FLAGS
    public const uint FofSilent = 0x0004;
    public const uint FofNoConfirmation = 0x0010;
    public const uint FofAllowUndo = 0x0040;
    public const uint FofNoConfirmMkdir = 0x0200;
    public const uint FofNoErrorUi = 0x0400;
    public const uint FofWantNukeWarning = 0x4000;
    public const uint FofxRecycleOnDelete = 0x0008_0000;

    /// <summary>TRANSFER_SOURCE_FLAGS: the item is going to the Recycle Bin.</summary>
    public const uint TsfDeleteRecycleIfPossible = 0x80;

    public const int ErrorAborted = unchecked((int)0x8000_4004); // E_ABORT

    // SHEmptyRecycleBin
    public const uint SherbNoConfirmation = 0x1;
    public const uint SherbNoProgressUi = 0x2;
    public const uint SherbNoSound = 0x4;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    public static extern void SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        [In] ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern int SHEmptyRecycleBinW(IntPtr hwnd, string pszRootPath, uint dwFlags);

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem
    {
        void BindToHandler(IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);

        void GetParent([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);

        void GetDisplayName(uint sigdnName, out IntPtr ppszName);

        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);

        void Compare([MarshalAs(UnmanagedType.Interface)] IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport]
    [Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperation
    {
        uint Advise([MarshalAs(UnmanagedType.Interface)] IFileOperationProgressSink pfops);

        void Unadvise(uint dwCookie);

        void SetOperationFlags(uint dwOperationFlags);

        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);

        void SetProgressDialog([MarshalAs(UnmanagedType.IUnknown)] object popd);

        void SetProperties([MarshalAs(UnmanagedType.IUnknown)] object pproparray);

        void SetOwnerWindow(IntPtr hwndOwner);

        void ApplyPropertiesToItem([MarshalAs(UnmanagedType.Interface)] IShellItem psiItem);

        void ApplyPropertiesToItems([MarshalAs(UnmanagedType.IUnknown)] object punkItems);

        void RenameItem([MarshalAs(UnmanagedType.Interface)] IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);

        void RenameItems([MarshalAs(UnmanagedType.IUnknown)] object pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);

        void MoveItem([MarshalAs(UnmanagedType.Interface)] IShellItem psiItem, [MarshalAs(UnmanagedType.Interface)] IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);

        void MoveItems([MarshalAs(UnmanagedType.IUnknown)] object punkItems, [MarshalAs(UnmanagedType.Interface)] IShellItem psiDestinationFolder);

        void CopyItem([MarshalAs(UnmanagedType.Interface)] IShellItem psiItem, [MarshalAs(UnmanagedType.Interface)] IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszCopyName, IntPtr pfopsItem);

        void CopyItems([MarshalAs(UnmanagedType.IUnknown)] object punkItems, [MarshalAs(UnmanagedType.Interface)] IShellItem psiDestinationFolder);

        void DeleteItem([MarshalAs(UnmanagedType.Interface)] IShellItem psiItem, IntPtr pfopsItem);

        void DeleteItems([MarshalAs(UnmanagedType.IUnknown)] object punkItems);

        void NewItem([MarshalAs(UnmanagedType.Interface)] IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName, [MarshalAs(UnmanagedType.LPWStr)] string pszTemplateName, IntPtr pfopsItem);

        [PreserveSig]
        int PerformOperations();

        [return: MarshalAs(UnmanagedType.Bool)]
        bool GetAnyOperationsAborted();
    }

    [ComImport]
    [Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();

        [PreserveSig] int FinishOperations(int hrResult);

        [PreserveSig] int PreRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);

        [PreserveSig] int PostRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, int hrRename, IShellItem psiNewlyCreated);

        [PreserveSig] int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);

        [PreserveSig] int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, int hrMove, IShellItem psiNewlyCreated);

        [PreserveSig] int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);

        [PreserveSig] int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, int hrCopy, IShellItem psiNewlyCreated);

        [PreserveSig] int PreDeleteItem(uint dwFlags, IShellItem psiItem);

        [PreserveSig] int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated);

        [PreserveSig] int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);

        [PreserveSig] int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, [MarshalAs(UnmanagedType.LPWStr)] string pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem psiNewItem);

        [PreserveSig] int UpdateProgress(uint iWorkTotal, uint iWorkSoFar);

        [PreserveSig] int ResetTimer();

        [PreserveSig] int PauseTimer();

        [PreserveSig] int ResumeTimer();
    }

    /// <summary>File-system path of a shell item, or <c>null</c>.</summary>
    public static string? PathOf(IShellItem? item)
    {
        if (item is null)
        {
            return null;
        }

        try
        {
            item.GetDisplayName(SigdnFileSystemPath, out var name);
            try
            {
                return Marshal.PtrToStringUni(name);
            }
            finally
            {
                Marshal.FreeCoTaskMem(name);
            }
        }
        catch (COMException)
        {
            return null;
        }
    }
}

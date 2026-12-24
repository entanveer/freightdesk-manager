using System.Runtime.InteropServices;

namespace FreightDesk.Manager.Mac.Native;

/// <summary>Calls into the macOS frameworks, for the few features the window toolkit does not offer.</summary>
internal static unsafe partial class ObjC
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";

    [LibraryImport(Lib, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint Class(string name);

    [LibraryImport(Lib, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint Sel(string name);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint target, nint selector);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint target, nint selector, nint a);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint target, nint selector, nint a, nint b);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint target, nint selector, nint a, nint b, nint c);

    [LibraryImport(Lib, EntryPoint = "objc_allocateClassPair", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint AllocateClass(nint parent, string name, nuint extraBytes);

    [LibraryImport(Lib, EntryPoint = "class_addMethod", StringMarshalling = StringMarshalling.Utf8)]
    private static partial byte AddMethod(nint cls, nint selector, nint function, string types);

    [LibraryImport(Lib, EntryPoint = "objc_registerClassPair")]
    private static partial void RegisterClass(nint cls);

    public static nint Send(nint target, string selector) => Send(target, Sel(selector));
    public static nint Send(nint target, string selector, nint a) => Send(target, Sel(selector), a);
    public static nint Send(nint target, string selector, nint a, nint b) => Send(target, Sel(selector), a, b);
    public static nint Send(nint target, string selector, nint a, nint b, nint c) => Send(target, Sel(selector), a, b, c);

    /// <summary>A BOOL answer; only its lowest byte is defined.</summary>
    public static bool Ask(nint target, string selector) => (Send(target, selector) & 0xff) != 0;

    public static nint New(string cls) => Send(Send(Class(cls), "alloc"), "init");

    public static nint Text(string text)
    {
        var utf8 = Marshal.StringToCoTaskMemUTF8(text);
        try
        {
            return Send(Class("NSString"), "stringWithUTF8String:", utf8);
        }
        finally
        {
            Marshal.FreeCoTaskMem(utf8);
        }
    }

    public static string Text(nint nsString) => Marshal.PtrToStringUTF8(Send(nsString, "UTF8String")) ?? "";

    /// <summary>Creates one object of a new class whose methods are the given functions.</summary>
    public static nint NewObject(string className, params (string Selector, nint Function, string Types)[] methods)
    {
        var cls = AllocateClass(Class("NSObject"), className, 0);
        foreach (var (selector, function, types) in methods) AddMethod(cls, Sel(selector), function, types);
        RegisterClass(cls);
        return Send(Send(cls, "alloc"), "init");
    }

    // ------------------------------------------------------------------ blocks (Apple's callback type)

    [StructLayout(LayoutKind.Sequential)]
    private struct Block
    {
        public nint Isa;
        public int Flags;
        public int Reserved;
        public nint Invoke;
        public nint Descriptor;
    }

    /// <summary>A block without captured values. It lives as long as the program, so create each one once.</summary>
    public static nint NewBlock(nint function)
    {
        var descriptor = (nuint*)NativeMemory.AllocZeroed(2, (nuint)sizeof(nuint));
        descriptor[1] = (nuint)sizeof(Block);
        var block = (Block*)NativeMemory.AllocZeroed((nuint)sizeof(Block));
        block->Isa = NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "_NSConcreteGlobalBlock");
        block->Flags = 1 << 28; // BLOCK_IS_GLOBAL
        block->Invoke = function;
        block->Descriptor = (nint)descriptor;
        return (nint)block;
    }

    public static void Call(nint block) => ((delegate* unmanaged<nint, void>)((Block*)block)->Invoke)(block);

    public static void Call(nint block, nuint value) => ((delegate* unmanaged<nint, nuint, void>)((Block*)block)->Invoke)(block, value);
}

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

internal static class DumpTlb
{
    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void LoadTypeLib(string file, out ITypeLib typelib);

    private static int Main()
    {
        ITypeLib lib;
        LoadTypeLib(Environment.SystemDirectory + "\\mstscax.dll", out lib);
        int count = lib.GetTypeInfoCount();
        Console.WriteLine("types=" + count);
        for (int i = 0; i < count; i++)
        {
            ITypeInfo info;
            lib.GetTypeInfo(i, out info);
            string name;
            string doc;
            int help;
            string helpfile;
            info.GetDocumentation(-1, out name, out doc, out help, out helpfile);
            if (name == null)
            {
                continue;
            }
            bool keep = name == "IMsRdpExtendedSettings";
            if (!keep)
            {
                Console.WriteLine("skip " + name);
                continue;
            }
            IntPtr attrPtr;
            info.GetTypeAttr(out attrPtr);
            System.Runtime.InteropServices.ComTypes.TYPEATTR attr = (System.Runtime.InteropServices.ComTypes.TYPEATTR)Marshal.PtrToStructure(attrPtr, typeof(System.Runtime.InteropServices.ComTypes.TYPEATTR));
            Console.WriteLine("TYPE " + name + " guid=" + attr.guid + " kind=" + attr.typekind + " funcs=" + attr.cFuncs + " vars=" + attr.cVars);
            if (attr.typekind == System.Runtime.InteropServices.ComTypes.TYPEKIND.TKIND_INTERFACE || attr.typekind == System.Runtime.InteropServices.ComTypes.TYPEKIND.TKIND_DISPATCH)
            {
                for (int f = 0; f < attr.cFuncs; f++)
                {
                    IntPtr fdPtr;
                    info.GetFuncDesc(f, out fdPtr);
                    System.Runtime.InteropServices.ComTypes.FUNCDESC fd = (System.Runtime.InteropServices.ComTypes.FUNCDESC)Marshal.PtrToStructure(fdPtr, typeof(System.Runtime.InteropServices.ComTypes.FUNCDESC));
                    string fname;
                    info.GetDocumentation(fd.memid, out fname, out doc, out help, out helpfile);
                    Console.WriteLine("  vft=" + fd.oVft + " id=" + fd.memid + " " + fname + " params=" + fd.cParams + " invoke=" + fd.invkind);
                    info.ReleaseFuncDesc(fdPtr);
                }
            }
            if (attr.typekind == System.Runtime.InteropServices.ComTypes.TYPEKIND.TKIND_ENUM)
            {
                for (int v = 0; v < attr.cVars; v++)
                {
                    IntPtr vdPtr;
                    info.GetVarDesc(v, out vdPtr);
                    System.Runtime.InteropServices.ComTypes.VARDESC vd = (System.Runtime.InteropServices.ComTypes.VARDESC)Marshal.PtrToStructure(vdPtr, typeof(System.Runtime.InteropServices.ComTypes.VARDESC));
                    string vname;
                    info.GetDocumentation(vd.memid, out vname, out doc, out help, out helpfile);
                    object val = Marshal.GetObjectForNativeVariant(vd.desc.lpvarValue);
                    Console.WriteLine("  " + vname + "=" + val);
                    info.ReleaseVarDesc(vdPtr);
                }
            }
            info.ReleaseTypeAttr(attrPtr);
        }
        return 0;
    }
}

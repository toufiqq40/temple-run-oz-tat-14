using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

class Program
{
    static string DumpIl(MethodDefinition m)
    {
        var sb = new System.Text.StringBuilder();
        if (!m.HasBody || m.Body == null) return "<no body> IsInternalCall=" + m.IsInternalCall + " ImplAttrs=" + m.ImplAttributes + " rva=" + m.RVA;
        foreach (var i in m.Body.Instructions)
            sb.AppendLine("  " + i.OpCode + " " + i.Operand);
        return sb.ToString();
    }

    static int Main(string[] args)
    {
        var managedDir = args[0];
        var targetPath = args.Length > 1 ? args[1] : "/data/data/com.disney.TempleRunOz.goo/files";
        var inDll = Path.Combine(managedDir, "UnityEngine.dll");
        var outDll = Path.Combine(managedDir, "UnityEngine_new.dll");

        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(managedDir);

        var asm = AssemblyDefinition.ReadAssembly(inDll, new ReaderParameters { AssemblyResolver = resolver });
        var appType = asm.MainModule.Types.First(t => t.FullName == "UnityEngine.Application");
        var prop = appType.Methods.First(m => m.Name == "get_persistentDataPath");

        Console.WriteLine("=== BEFORE ===");
        Console.WriteLine($"IsInternalCall={prop.IsInternalCall} IsPInvokeImpl={prop.IsPInvokeImpl} Attrs={prop.Attributes} ImplAttrs={prop.ImplAttributes}");
        Console.WriteLine(DumpIl(prop));

        var mscorlib = resolver.Resolve(asm.MainModule.AssemblyReferences.First(r => r.Name == "mscorlib"));
        var createDir = asm.MainModule.ImportReference(
            mscorlib.MainModule.Types.First(t => t.FullName == "System.IO.Directory")
                    .Methods.First(m => m.Name == "CreateDirectory" && m.Parameters.Count == 1));

        prop.IsInternalCall = false;
        prop.IsPInvokeImpl = false;
        prop.PInvokeInfo = null;
        prop.Attributes = (MethodAttributes)((int)prop.Attributes & ~0x2000); // clear PinvokeImpl bit
        prop.Attributes = (MethodAttributes)((int)prop.Attributes & ~0x0400); // clear Abstract bit
        prop.ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed;

        var body = new MethodBody(prop);
        body.InitLocals = false;
        body.MaxStackSize = 8;
        prop.Body = body;

        var il = body.GetILProcessor();
        il.Append(il.Create(OpCodes.Ldstr, targetPath));
        il.Append(il.Create(OpCodes.Call, createDir));
        il.Append(il.Create(OpCodes.Pop));
        il.Append(il.Create(OpCodes.Ldstr, targetPath));
        il.Append(il.Create(OpCodes.Ret));

        Console.WriteLine("=== EDITING (in memory) ===");
        Console.WriteLine($"HasBody={prop.HasBody} Insns={prop.Body.Instructions.Count}");

        asm.Write(outDll);
        asm.Dispose();

        var check = AssemblyDefinition.ReadAssembly(outDll, new ReaderParameters { AssemblyResolver = resolver });
        var v = check.MainModule.Types.First(t => t.FullName == "UnityEngine.Application")
                     .Methods.First(m => m.Name == "get_persistentDataPath");
        Console.WriteLine("=== AFTER (re-read from disk) ===");
        Console.WriteLine($"IsInternalCall={v.IsInternalCall} IsPInvokeImpl={v.IsPInvokeImpl} ImplAttrs={v.ImplAttributes} rva={v.RVA}");
        Console.WriteLine(DumpIl(v));
        var ok = v.HasBody && v.Body != null && v.Body.Instructions.Count >= 5;
        Console.WriteLine(ok ? "SUCCESS: body persisted" : "FAILURE: body missing");
        return ok ? 0 : 2;
    }
}

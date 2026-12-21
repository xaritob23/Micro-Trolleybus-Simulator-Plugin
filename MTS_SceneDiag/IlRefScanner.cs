using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace MTS_SceneDiag
{
    /// <summary>
    /// Компактный сканер ссылок из CIL-байткода методов (без System.Reflection.Emit).
    /// Извлекает строки, вызываемые методы, обращаемые поля и упоминаемые типы.
    /// </summary>
    internal static class IlRefScanner
    {
        private const int MaxStringsPerMethod = 40;
        private const int MaxCallsPerMethod = 60;
        private const int MaxFieldsPerMethod = 60;
        private const int MaxTypesPerMethod = 30;
        private const int MaxStringLen = 100;

        // Тип операнда для однобайтовых опкодов ECMA-335 (0x00..0xFF)
        private enum OpSize : byte
        {
            None = 0,
            I1 = 1,
            I4 = 2,
            I8 = 3,
            R4 = 4,
            R8 = 5,
            Br1 = 6,
            Br4 = 7,
            Switch = 8,
            Field = 9,
            Method = 10,
            Type = 11,
            String = 12,
            Tok = 13,
            Sig = 14,
            PrefixFE = 15,
            Unknown = 255
        }

        private static readonly OpSize[] SingleByteOps = BuildSingleByteTable();

        private static OpSize[] BuildSingleByteTable()
        {
            var t = new OpSize[256];
            for (int i = 0; i < 256; i++) t[i] = OpSize.Unknown;

            // 0x00..0x0D: nop, break, ldarg.0..3, ldloc.0..3, stloc.0..3
            for (int i = 0x00; i <= 0x0D; i++) t[i] = OpSize.None;
            // 0x0E..0x13: ldarg.s, ldarga.s, starg.s, ldloc.s, ldloca.s, stloc.s
            for (int i = 0x0E; i <= 0x13; i++) t[i] = OpSize.I1;
            // 0x14..0x1E: ldnull, ldc.i4.m1, ldc.i4.0..8
            for (int i = 0x14; i <= 0x1E; i++) t[i] = OpSize.None;
            t[0x1F] = OpSize.I1; // ldc.i4.s
            t[0x20] = OpSize.I4; // ldc.i4
            t[0x21] = OpSize.I8; // ldc.i8
            t[0x22] = OpSize.R4; // ldc.r4
            t[0x23] = OpSize.R8; // ldc.r8
            t[0x25] = OpSize.None; // dup
            t[0x26] = OpSize.None; // pop
            t[0x27] = OpSize.Method; // jmp
            t[0x28] = OpSize.Method; // call
            t[0x29] = OpSize.Sig; // calli
            t[0x2A] = OpSize.None; // ret
            for (int i = 0x2B; i <= 0x37; i++) t[i] = OpSize.Br1;
            for (int i = 0x38; i <= 0x44; i++) t[i] = OpSize.Br4;
            t[0x45] = OpSize.Switch;
            for (int i = 0x46; i <= 0x6E; i++) t[i] = OpSize.None;
            t[0x6F] = OpSize.Method; // callvirt
            t[0x70] = OpSize.Type; // cpobj
            t[0x71] = OpSize.Type; // ldobj
            t[0x72] = OpSize.String; // ldstr
            t[0x73] = OpSize.Method; // newobj
            t[0x74] = OpSize.Type; // castclass
            t[0x75] = OpSize.Type; // isinst
            t[0x76] = OpSize.None; // conv.r.un
            t[0x79] = OpSize.Type; // unbox
            t[0x7A] = OpSize.None; // throw
            t[0x7B] = OpSize.Field; // ldfld
            t[0x7C] = OpSize.Field; // ldflda
            t[0x7D] = OpSize.Field; // stfld
            t[0x7E] = OpSize.Field; // ldsfld
            t[0x7F] = OpSize.Field; // ldsflda
            t[0x80] = OpSize.Field; // stsfld
            t[0x81] = OpSize.Type; // stobj
            for (int i = 0x82; i <= 0x8B; i++) t[i] = OpSize.None;
            t[0x8C] = OpSize.Type; // box
            t[0x8D] = OpSize.Type; // newarr
            t[0x8E] = OpSize.None; // ldlen
            t[0x8F] = OpSize.Type; // ldelema
            for (int i = 0x90; i <= 0xA2; i++) t[i] = OpSize.None;
            t[0xA3] = OpSize.Type; // ldelem
            t[0xA4] = OpSize.Type; // stelem
            t[0xA5] = OpSize.Type; // unbox.any
            for (int i = 0xB3; i <= 0xBA; i++) t[i] = OpSize.None;
            t[0xC2] = OpSize.Type; // refanyval
            t[0xC3] = OpSize.None; // ckfinite
            t[0xC6] = OpSize.Type; // mkrefany
            t[0xD0] = OpSize.Tok; // ldtoken
            for (int i = 0xD1; i <= 0xDC; i++) t[i] = OpSize.None;
            t[0xDD] = OpSize.Br4; // leave
            t[0xDE] = OpSize.Br1; // leave.s
            t[0xDF] = OpSize.None; // stind.i
            t[0xE0] = OpSize.None; // conv.u
            t[0xFE] = OpSize.PrefixFE;
            return t;
        }

        private static bool IsNoisyCall(string full)
        {
            if (full.StartsWith("Vector2.op_", StringComparison.Ordinal)) return true;
            if (full.StartsWith("Vector3.op_", StringComparison.Ordinal)) return true;
            if (full.StartsWith("Vector4.op_", StringComparison.Ordinal)) return true;
            if (full.StartsWith("Quaternion.op_", StringComparison.Ordinal)) return true;
            if (full.StartsWith("Color.op_", StringComparison.Ordinal)) return true;
            if (full.StartsWith("Mathf.", StringComparison.Ordinal)) return true;
            if (full.StartsWith("System.Collections.", StringComparison.Ordinal)) return true;
            if (full.StartsWith("System.Runtime.", StringComparison.Ordinal)) return true;
            if (full.StartsWith("System.Diagnostics.", StringComparison.Ordinal)) return true;
            if (full.StartsWith("System.Math.", StringComparison.Ordinal)) return true;
            if (full.StartsWith("String.Concat", StringComparison.Ordinal)) return true;
            if (full.StartsWith("String.Format", StringComparison.Ordinal)) return true;
            if (full.StartsWith("Object..ctor", StringComparison.Ordinal)) return true;
            if (full.StartsWith("System.Object..ctor", StringComparison.Ordinal)) return true;
            if (full.StartsWith("MonoBehaviour..ctor", StringComparison.Ordinal)) return true;
            if (full.StartsWith("ScriptableObject..ctor", StringComparison.Ordinal)) return true;
            return false;
        }

        private static string ShortType(Type t)
        {
            if (t == null) return "?";
            string n = t.FullName ?? t.Name;
            if (n.StartsWith("UnityEngine.", StringComparison.Ordinal)) return n.Substring(12);
            if (n.StartsWith("System.", StringComparison.Ordinal)) return n;
            return n;
        }

        private static void AddUnique(List<string> list, HashSet<string> seen, string val, int max)
        {
            if (list.Count >= max) return;
            if (string.IsNullOrEmpty(val)) return;
            if (seen.Add(val)) list.Add(val);
        }

        private static string Escape(string s)
        {
            if (s.Length > MaxStringLen) s = s.Substring(0, MaxStringLen) + "...";
            return s.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t").Replace("\"", "\\\"");
        }

        public static void AppendMethodRefs(MethodBase mb, StringBuilder sb)
        {
            if (mb == null) return;
            MethodBody body;
            try { body = mb.GetMethodBody(); }
            catch (Exception) { return; }
            if (body == null) return;

            byte[] il;
            try { il = body.GetILAsByteArray(); }
            catch (Exception) { return; }
            if (il == null || il.Length == 0) return;

            Module mod = mb.Module;
            Type[] typeArgs = null;
            Type[] methodArgs = null;
            try
            {
                if (mb.DeclaringType != null && mb.DeclaringType.IsGenericType)
                    typeArgs = mb.DeclaringType.GetGenericArguments();
                if (mb.IsGenericMethod)
                    methodArgs = mb.GetGenericArguments();
            }
            catch (Exception) { }

            var strs = new List<string>();
            var strSeen = new HashSet<string>(StringComparer.Ordinal);
            var calls = new List<string>();
            var callSeen = new HashSet<string>(StringComparer.Ordinal);
            var fields = new List<string>();
            var fieldSeen = new HashSet<string>(StringComparer.Ordinal);
            var types = new List<string>();
            var typeSeen = new HashSet<string>(StringComparer.Ordinal);
            bool partial = false;

            int i = 0;
            while (i < il.Length)
            {
                byte op = il[i++];
                OpSize sz = SingleByteOps[op];
                if (sz == OpSize.PrefixFE)
                {
                    if (i >= il.Length) { partial = true; break; }
                    byte op2 = il[i++];
                    switch (op2)
                    {
                        case 0x00: case 0x01: case 0x02: case 0x03: case 0x04: case 0x05:
                        case 0x0F: case 0x11: case 0x13: case 0x14: case 0x17: case 0x18:
                        case 0x1A: case 0x1E:
                            sz = OpSize.None; break;
                        case 0x06: case 0x07:
                            sz = OpSize.Method; break;
                        case 0x09: case 0x0A: case 0x0B: case 0x0C: case 0x0D: case 0x0E:
                            if (i + 2 > il.Length) { partial = true; break; }
                            i += 2;
                            continue;
                        case 0x12: case 0x19:
                            sz = OpSize.I1; break;
                        case 0x15: case 0x16: case 0x1C:
                            sz = OpSize.Type; break;
                        default:
                            partial = true;
                            sz = OpSize.Unknown;
                            break;
                    }
                    if (partial) break;
                }

                if (sz == OpSize.Unknown) { partial = true; break; }

                int tok;
                switch (sz)
                {
                    case OpSize.None:
                        break;
                    case OpSize.I1:
                    case OpSize.Br1:
                        i += 1;
                        break;
                    case OpSize.I4:
                    case OpSize.R4:
                    case OpSize.Br4:
                    case OpSize.Sig:
                        i += 4;
                        break;
                    case OpSize.I8:
                    case OpSize.R8:
                        i += 8;
                        break;
                    case OpSize.Switch:
                        if (i + 4 > il.Length) { partial = true; break; }
                        int count = BitConverter.ToInt32(il, i);
                        i += 4;
                        if (count < 0 || i + (long)count * 4 > il.Length) { partial = true; break; }
                        i += count * 4;
                        break;
                    case OpSize.String:
                        if (i + 4 > il.Length) { partial = true; break; }
                        tok = BitConverter.ToInt32(il, i);
                        i += 4;
                        try
                        {
                            string s = mod.ResolveString(tok);
                            if (s != null && s.Length > 0)
                                AddUnique(strs, strSeen, "\"" + Escape(s) + "\"", MaxStringsPerMethod);
                        }
                        catch (Exception) { }
                        break;
                    case OpSize.Method:
                        if (i + 4 > il.Length) { partial = true; break; }
                        tok = BitConverter.ToInt32(il, i);
                        i += 4;
                        try
                        {
                            MethodBase target = mod.ResolveMethod(tok, typeArgs, methodArgs);
                            if (target != null)
                            {
                                string tn = ShortType(target.DeclaringType) + "." + target.Name;
                                if (!IsNoisyCall(tn))
                                    AddUnique(calls, callSeen, tn, MaxCallsPerMethod);
                            }
                        }
                        catch (Exception) { }
                        break;
                    case OpSize.Field:
                        if (i + 4 > il.Length) { partial = true; break; }
                        tok = BitConverter.ToInt32(il, i);
                        i += 4;
                        try
                        {
                            FieldInfo fi = mod.ResolveField(tok, typeArgs, methodArgs);
                            if (fi != null)
                            {
                                string fn = ShortType(fi.DeclaringType) + "." + fi.Name;
                                AddUnique(fields, fieldSeen, fn, MaxFieldsPerMethod);
                            }
                        }
                        catch (Exception) { }
                        break;
                    case OpSize.Type:
                        if (i + 4 > il.Length) { partial = true; break; }
                        tok = BitConverter.ToInt32(il, i);
                        i += 4;
                        try
                        {
                            Type rt = mod.ResolveType(tok, typeArgs, methodArgs);
                            if (rt != null)
                            {
                                string tn = ShortType(rt);
                                if (!tn.StartsWith("System.", StringComparison.Ordinal))
                                    AddUnique(types, typeSeen, tn, MaxTypesPerMethod);
                            }
                        }
                        catch (Exception) { }
                        break;
                    case OpSize.Tok:
                        if (i + 4 > il.Length) { partial = true; break; }
                        tok = BitConverter.ToInt32(il, i);
                        i += 4;
                        try
                        {
                            MemberInfo mi = mod.ResolveMember(tok, typeArgs, methodArgs);
                            if (mi != null)
                            {
                                Type tTok = mi as Type;
                                string tokLabel = tTok != null
                                    ? ShortType(tTok)
                                    : ShortType(mi.DeclaringType) + "." + mi.Name;
                                AddUnique(types, typeSeen, "tok:" + tokLabel, MaxTypesPerMethod);
                            }
                        }
                        catch (Exception) { }
                        break;
                }
                if (partial || i > il.Length) break;
            }

            if (strs.Count == 0 && calls.Count == 0 && fields.Count == 0 && types.Count == 0)
                return;

            sb.Append("  ");
            sb.Append(mb.IsStatic ? "static " : "");
            var miInfo = mb as MethodInfo;
            if (miInfo != null) sb.Append(ShortType(miInfo.ReturnType)).Append(' ');
            sb.Append(mb.Name).Append('(');
            ParameterInfo[] ps = mb.GetParameters();
            for (int p = 0; p < ps.Length; p++)
            {
                if (p > 0) sb.Append(", ");
                sb.Append(ShortType(ps[p].ParameterType));
            }
            sb.Append(')');
            if (partial) sb.Append(" [partial]");
            sb.AppendLine();

            if (strs.Count > 0)
                sb.AppendLine("    str: " + string.Join(", ", strs.ToArray()));
            if (fields.Count > 0)
                sb.AppendLine("    fld: " + string.Join(", ", fields.ToArray()));
            if (calls.Count > 0)
                sb.AppendLine("    call: " + string.Join(", ", calls.ToArray()));
            if (types.Count > 0)
                sb.AppendLine("    type: " + string.Join(", ", types.ToArray()));
        }
    }
}

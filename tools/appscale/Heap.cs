using System.Reflection;
using System.Runtime.CompilerServices;

/// <summary>
/// A walk over an object graph that adds up the managed bytes reachable from each root and groups them by the field that holds them.
/// Sizes are estimates (object header 16 bytes, fields at their natural size); good enough to tell which structure dominates.
/// </summary>
sealed class Heap
{
    private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, (long Bytes, long Count)> _byKey = [];
    private static readonly Dictionary<Type, int> Sizes = [];
    private static readonly Dictionary<Type, FieldInfo[]> Fields = [];

    public long Total { get; private set; }

    public Dictionary<string, long> Elems { get; } = [];

    public Dictionary<string, (long Bytes, long Count)> ByKey => _byKey;

    public long Walk(object? root, string label)
    {
        long before = Total;
        if (root is not null)
        {
            var stack = new Stack<(object Obj, string Key)>();
            stack.Push((root, label));
            while (stack.Count > 0)
            {
                (object o, string key) = stack.Pop();
                if (!_seen.Add(o))
                {
                    continue;
                }

                Type t = o.GetType();
                if (t.Name == "FragmentTree")
                {
                    Console.WriteLine($"  [tree] a fragment tree is reached through {key}");
                }

                long size;
                if (t.Name.StartsWith("ConcurrentDictionary", StringComparison.Ordinal) || t.Name.StartsWith("HashSet", StringComparison.Ordinal) || t.Name.StartsWith("Dictionary", StringComparison.Ordinal))
                {
                    var count = t.GetProperty("Count")?.GetValue(o);
                    Console.WriteLine($"  [map] {key} : {t.Name}<{string.Join(",", t.GetGenericArguments().Select(a => a.Name))}> count {count}");
                }

                if (o is string s)
                {
                    size = 22 + (2L * s.Length);
                }
                else if (t.IsArray)
                {
                    Type el = t.GetElementType()!;
                    var a = (Array)o;
                    size = 24 + ((long)a.Length * SizeOf(el));
                    if (!el.IsPrimitive && !el.IsEnum)
                    {
                        string ek = key + "[]";
                        if (el.IsValueType)
                        {
                            foreach (FieldInfo f in FieldsOf(el))
                            {
                                if (f.FieldType.IsValueType)
                                {
                                    continue;
                                }

                                foreach (object? item in a)
                                {
                                    Push(stack, f.GetValue(item), key + "[]");
                                }
                            }
                        }
                        else
                        {
                            foreach (object? item in a)
                            {
                                Push(stack, item, ek);
                            }
                        }
                    }
                }
                else
                {
                    size = 16;
                    foreach (FieldInfo f in FieldsOf(t))
                    {
                        size += SizeOf(f.FieldType);
                        if (!f.FieldType.IsValueType)
                        {
                            Push(stack, f.GetValue(o), t.Name + "." + f.Name);
                        }
                        else if (!f.FieldType.IsPrimitive && !f.FieldType.IsEnum)
                        {
                            PushStruct(stack, f.GetValue(o), t.Name + "." + f.Name);
                        }
                    }
                }

                Total += size;
                string full = key + " : " + (t.IsArray ? t.GetElementType()!.Name + "[]" : t.Name);
                _byKey.TryGetValue(full, out var cur);
                _byKey[full] = (cur.Bytes + size, cur.Count + 1);
                if (o is Array arr)
                {
                    Elems[full] = Elems.GetValueOrDefault(full) + arr.Length;
                }
                string owner = "owner " + (key.Contains('.', StringComparison.Ordinal) ? key[..key.IndexOf('.', StringComparison.Ordinal)] : key);
                _byKey.TryGetValue(owner, out var cur3);
                _byKey[owner] = (cur3.Bytes + size, cur3.Count + 1);
                string tn = "type " + (t.IsArray ? t.GetElementType()!.Name + "[]" : t.Name);
                _byKey.TryGetValue(tn, out var cur2);
                _byKey[tn] = (cur2.Bytes + size, cur2.Count + 1);
            }
        }

        return Total - before;
    }

    private static void PushStruct(Stack<(object, string)> stack, object? boxed, string key)
    {
        if (boxed is null)
        {
            return;
        }

        foreach (FieldInfo f in FieldsOf(boxed.GetType()))
        {
            if (!f.FieldType.IsValueType)
            {
                Push(stack, f.GetValue(boxed), key + "." + f.Name);
            }
            else if (!f.FieldType.IsPrimitive && !f.FieldType.IsEnum)
            {
                PushStruct(stack, f.GetValue(boxed), key + "." + f.Name);
            }
        }
    }

    private static void Push(Stack<(object, string)> stack, object? o, string key)
    {
        if (o is null || o is Type || o is Delegate d && d.Target is null || o is Pointer)
        {
            return;
        }

        stack.Push((o, key));
    }

    private static FieldInfo[] FieldsOf(Type t)
    {
        if (Fields.TryGetValue(t, out FieldInfo[]? cached))
        {
            return cached;
        }

        var list = new List<FieldInfo>();
        for (Type? c = t; c is not null && c != typeof(object); c = c.BaseType)
        {
            foreach (FieldInfo f in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!f.FieldType.IsPointer && !f.FieldType.IsByRefLike)
                {
                    list.Add(f);
                }
            }
        }

        return Fields[t] = [.. list];
    }

    private static int SizeOf(Type t)
    {
        if (!t.IsValueType)
        {
            return 8;
        }

        if (Sizes.TryGetValue(t, out int n))
        {
            return n;
        }

        n = t.IsEnum ? SizeOf(Enum.GetUnderlyingType(t)) : (int)typeof(Unsafe).GetMethod("SizeOf")!.MakeGenericMethod(t).Invoke(null, null)!;
        return Sizes[t] = n;
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Il2CppCore.DataCenter;
using MelonLoader;
using UnityEngine;

namespace JondoFix
{
    /// <summary>
    /// First iteration of the client-side Belíade pack. The 3.6 client has no breed 21, no
    /// 6245/6246 bodies, no 676+ heads and no 33198+ spells: everything comes from the 3.8
    /// extraction in <see cref="BelideDataBlob"/>. Data roots are found by name at runtime, so
    /// this keeps compiling against any 3.6.10.x interop assemblies. Every failure is logged
    /// instead of thrown: a missing entry must not take the client down.
    /// </summary>
    internal static class BelideClientData
    {
        private const string Tag = "[JondoFix Belíade]";
        private static bool _done;

        private static readonly string[] Bundles =
        {
            "Characters/Bones/bones_assets_bone_10433.bundle",
            "Characters/Bones/bones_assets_bone_6245.bundle",
            "Characters/Bones/bones_assets_bone_6246.bundle",
            "Characters/Bones/bones_assets_bonesanimlabelevents.bundle",
            "Characters/Skins/skins_assets_skin_6245.bundle",
            "Characters/Skins/skins_assets_skin_6246.bundle",
            "Characters/Vfx/vfx-bellaphone_assets_all.bundle",
            "Map/Textures/Effects/mapeffects_assets_emissives-62465.bundle",
        };

        internal static void Install()
        {
            if (_done) return;
            _done = true;

            LoadBundles();

            // Disabled: adding entries to the 3.6 data roots broke the character creator.
            // DumpRoots() and the Inject(...) calls are kept for a later, verified attempt.
            // DumpRoots();
            // Inject("breed", BelideDataBlob.Breeds);
            // Inject("body", BelideDataBlob.Bodies);
            // Inject("head", BelideDataBlob.Heads);
            // Inject("spellvariant", BelideDataBlob.SpellVariants);
            // Inject("spelllevel", BelideDataBlob.SpellLevels);
            // Inject("spell", BelideDataBlob.Spells);
        }

        private static void LoadBundles()
        {
            string content = Path.Combine(Application.streamingAssetsPath, "Content");
            int loaded = 0;
            foreach (string relative in Bundles)
            {
                string path = Path.Combine(content, relative.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    if (!File.Exists(path)) { Warn("bundle ausente: " + path); continue; }
                    var bundle = AssetBundle.LoadFromFile(path);
                    if (bundle == null) { Warn("no se pudo cargar: " + relative); continue; }
                    loaded++;
                    MelonLogger.Msg(Tag + " bundle: " + relative);
                }
                catch (Exception ex) { Warn("bundle " + relative + ": " + ex.Message); }
            }
            MelonLogger.Msg(Tag + " " + loaded + "/" + Bundles.Length + " bundles cargados.");
        }

        /// <summary>Logs the fields of DataCenterModule, so a failed lookup can be fixed from the log.</summary>
        private static void DumpRoots()
        {
            try
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                var names = new List<string>();
                foreach (var f in typeof(DataCenterModule).GetFields(flags))
                    if (IsWanted(f.Name)) names.Add(f.Name);
                foreach (var p in typeof(DataCenterModule).GetProperties(flags))
                    if (IsWanted(p.Name)) names.Add(p.Name);
                foreach (var name in names.Distinct())
                {
                    object root = FindRoot(name.Replace("DataRoot", "").Replace("dataRoot", ""));
                    object objects = root == null ? null : ObjectsOf(root);
                    MelonLogger.Msg(Tag + " data root " + name + " (" +
                                    (root == null ? "nulo" : root.GetType().Name) + "): " + Count(objects) + " objetos");
                }
            }
            catch (Exception ex) { Warn("data roots: " + ex.Message); }
        }

        private static void Inject(string keyword, string json)
        {
            try
            {
                object root = FindRoot(keyword);
                if (root == null) { Warn("sin data root para «" + keyword + "»"); return; }
                object objects = ObjectsOf(root);
                if (objects == null) { Warn("sin GetObjects() para «" + keyword + "»"); return; }

                Type element = ElementType(objects);
                if (element == null) { Warn("tipo de elemento desconocido en «" + keyword + "»"); return; }

                using var doc = JsonDocument.Parse(json);
                int added = 0, skipped = 0;
                foreach (var entry in doc.RootElement.EnumerateArray())
                {
                    int id = entry.TryGetProperty("id", out var idNode) && idNode.TryGetInt32(out int value)
                        ? value : 0;
                    if (id != 0 && Contains(objects, id)) { skipped++; continue; }

                    object instance = New(element);
                    if (instance == null) { Warn("no se pudo crear " + element.Name); continue; }
                    Fill(instance, entry, element, 0);
                    if (Add(objects, instance)) added++;
                    else Warn("no se pudo añadir el objeto " + id + " a «" + keyword + "»");
                }
                MelonLogger.Msg(Tag + " " + keyword + ": " + added + " añadidos, " + skipped + " ya presentes.");
            }
            catch (Exception ex) { Warn(keyword + ": " + ex.Message); }
        }

        private static object FindRoot(string keyword)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            foreach (var f in typeof(DataCenterModule).GetFields(flags))
            {
                if (Matches(f.Name, keyword)) return f.GetValue(null);
            }
            foreach (var p in typeof(DataCenterModule).GetProperties(flags))
            {
                if (Matches(p.Name, keyword) && p.CanRead) return p.GetValue(null);
            }
            return null;
        }

        private static bool Matches(string name, string keyword)
            => name.IndexOf("DataRoot", StringComparison.OrdinalIgnoreCase) >= 0 &&
               name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool IsWanted(string name)
            => name.IndexOf("DataRoot", StringComparison.OrdinalIgnoreCase) >= 0 &&
               (name.IndexOf("breed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("body", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("head", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("spell", StringComparison.OrdinalIgnoreCase) >= 0);

        private static object ObjectsOf(object root)
        {
            var m = root.GetType().GetMethod("GetObjects", BindingFlags.Public | BindingFlags.Instance);
            if (m != null) return m.Invoke(root, null);
            foreach (var p in root.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (p.Name.IndexOf("Objects", StringComparison.OrdinalIgnoreCase) >= 0 && p.CanRead)
                    return p.GetValue(root);
            return null;
        }

        private static Type ElementType(object collection)
        {
            var t = collection.GetType();
            if (t.IsArray) return t.GetElementType();
            if (t.IsGenericType) return t.GetGenericArguments()[0];
            var indexer = t.GetProperty("Item");
            if (indexer != null) return indexer.PropertyType;
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                if (m.Name == "Add" && m.GetParameters().Length == 1) return m.GetParameters()[0].ParameterType;
            return null;
        }

        private static int Count(object collection)
        {
            if (collection == null) return 0;
            if (collection is ICollection generic) return generic.Count;
            var p = collection.GetType().GetProperty("Count");
            if (p != null && p.GetValue(collection) is int n) return n;
            return -1;
        }

        private static bool Contains(object collection, int id)
        {
            try
            {
                if (collection is IEnumerable sequence)
                    foreach (var item in sequence)
                        if (item != null && IdOf(item) == id) return true;
            }
            catch { }
            return false;
        }

        private static int IdOf(object item)
        {
            var member = FindMember(item.GetType(), "id");
            if (member == null) return 0;
            try
            {
                object value = member.Get(item);
                return value is int n ? n : value is long l ? (int)l : 0;
            }
            catch { return 0; }
        }

        private static bool Add(object collection, object item)
        {
            var type = collection.GetType();
            var add = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "Add" && m.GetParameters().Length == 1 &&
                                     m.GetParameters()[0].ParameterType.IsAssignableFrom(item.GetType()));
            if (add != null) { add.Invoke(collection, new[] { item }); return true; }
            if (collection is IList list) { list.Add(item); return true; }
            return false;
        }

        private static object New(Type type)
        {
            try { return Activator.CreateInstance(type); }
            catch { }
            try
            {
                var fromJson = typeof(JsonUtility).GetMethod("FromJson",
                    new[] { typeof(string), typeof(Type) });
                return fromJson?.Invoke(null, new object[] { "{}", type });
            }
            catch { return null; }
        }

        /// <summary>Il2CppInterop exposes most data fields as properties, so look for both.</summary>
        private sealed class Member
        {
            private readonly FieldInfo _field;
            private readonly PropertyInfo _property;

            internal Member(FieldInfo field) { _field = field; }
            internal Member(PropertyInfo property) { _property = property; }

            internal Type Type => _field != null ? _field.FieldType : _property.PropertyType;
            internal bool CanWrite => _field != null ? !_field.IsInitOnly : _property.CanWrite;
            internal object Get(object target) => _field != null ? _field.GetValue(target) : _property.GetValue(target);
            internal void Set(object target, object value)
            {
                if (_field != null) _field.SetValue(target, value);
                else _property.SetValue(target, value);
            }
        }

        private static Member FindMember(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            string wanted = name.Replace("_", "");
            for (var t = type; t != null; t = t.BaseType)
            {
                foreach (var f in t.GetFields(flags))
                    if (Same(f.Name, name, wanted)) return new Member(f);
                foreach (var p in t.GetProperties(flags))
                    if (Same(p.Name, name, wanted)) return new Member(p);
            }
            return null;
        }

        private static bool Same(string candidate, string name, string wanted)
        {
            string plain = candidate.Replace("_", "");
            return string.Equals(plain, name, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(plain, wanted, StringComparison.OrdinalIgnoreCase);
        }

        private static void Fill(object target, JsonElement json, Type type, int depth)
        {
            if (depth > 8 || json.ValueKind != JsonValueKind.Object) return;
            foreach (var property in json.EnumerateObject())
            {
                var member = FindMember(type, property.Name);
                if (member == null || !member.CanWrite) continue;
                try
                {
                    object value = Convert(property.Value, member.Type, depth + 1);
                    if (value != null) member.Set(target, value);
                }
                catch { }
            }
        }

        private static object Convert(JsonElement node, Type type, int depth)
        {
            if (node.ValueKind == JsonValueKind.Null) return null;

            if (type.IsEnum)
            {
                if (node.ValueKind == JsonValueKind.String)
                    return Enum.Parse(type, node.GetString());
                return Enum.ToObject(type, node.GetInt32());
            }
            if (type == typeof(string)) return node.ValueKind == JsonValueKind.String
                ? node.GetString() : node.ToString();
            if (type == typeof(bool)) return node.ValueKind == JsonValueKind.True;
            if (type == typeof(int)) return node.GetInt32();
            if (type == typeof(long)) return node.GetInt64();
            if (type == typeof(short)) return node.GetInt16();
            if (type == typeof(float)) return (float)node.GetDouble();
            if (type == typeof(double)) return node.GetDouble();

            if (node.ValueKind == JsonValueKind.Array || IsArrayWrapper(node))
            {
                Type element = type.IsGenericType ? type.GetGenericArguments()[0] : null;
                if (element == null) return null;
                object list = New(type);
                if (list == null) return null;
                var add = type.GetMethod("Add");
                var values = IsArrayWrapper(node) ? node.GetProperty("Array").EnumerateArray()
                                                  : node.EnumerateArray();
                foreach (var item in values)
                {
                    object child = Convert(item, element, depth + 1);
                    if (child == null) continue;
                    if (add != null) add.Invoke(list, new[] { child });
                    else if (list is IList plain) plain.Add(child);
                }
                return list;
            }

            if (node.ValueKind == JsonValueKind.Object)
            {
                object child = New(type);
                if (child != null) Fill(child, node, type, depth + 1);
                return child;
            }
            return null;
        }

        private static bool IsArrayWrapper(JsonElement node)
            => node.ValueKind == JsonValueKind.Object && node.TryGetProperty("Array", out _);

        private static void Warn(string message)
            => MelonLogger.Warning(Tag + " " + message);
    }
}

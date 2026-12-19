using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Execution
{
    /// <summary>
    /// 批内<b>重复冲突键</b>的检测与消解（D137）。
    /// <para>
    /// 位置：<b>构建期</b>（发 SQL 之前）。三件事：
    /// <list type="number">
    /// <item>按冲突键把实体分组，找出重复；</item>
    /// <item>按 <see cref="DuplicateKeyBehavior"/> 抛或保留一条；</item>
    /// <item>返回被丢弃的条数，供结果/日志解释。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>键等价性用 CLR 比较</b>（<c>object.Equals</c>）：这正是「库内能保证一致」的边界。
    /// 数据库的排序规则可能更宽（SQL Server / MySQL 默认大小写不敏感，实测 <c>'LOT-A'</c> 与
    /// <c>'lot-a'</c> 在它们眼里是同一个键，而 PG / Oracle / SQLite 是两个），
    /// 库内若按某家 collation 归一，就会在另一家把两个<b>不同</b>的键合并成一行 —— 那才是真错值。
    /// 故：只认精确相等，剩下的交给数据库（可能仍会报重复键，也可能落成两行）。
    /// </para>
    /// </summary>
    internal static class DuplicateKeyInspector
    {
        /// <summary>
        /// 检测并按策略消解重复键。
        /// </summary>
        /// <param name="entities">待写入实体（会<b>原地</b>删除被丢弃的项，保持相对顺序）。</param>
        /// <param name="keys">冲突键列（非空）。</param>
        /// <param name="behavior">处置策略。</param>
        /// <param name="dialectName">方言名，仅用于异常文案。</param>
        /// <returns>被丢弃的条数（<see cref="DuplicateKeyBehavior.ThrowException"/> 时恒为 0 —— 直接抛了）。</returns>
        internal static int Resolve<T>(
            IList<T> entities,
            IList<ColumnInfo> keys,
            DuplicateKeyBehavior behavior,
            string dialectName) where T : class
        {
            // 快路径：0/1 条不可能重复（Upsert 的绝大多数调用是单条或少量）。
            if (entities == null || entities.Count <= 1 || keys == null || keys.Count == 0)
            {
                return 0;
            }

            Dictionary<KeyTuple, int> firstIndex = new Dictionary<KeyTuple, int>(FirstIndexComparer.Instance);
            List<int> duplicates = null;

            for (int i = 0; i < entities.Count; i++)
            {
                KeyTuple tuple = KeyTuple.Build(entities[i], keys);
                int existing;
                if (firstIndex.TryGetValue(tuple, out existing))
                {
                    if (behavior == DuplicateKeyBehavior.ThrowException)
                    {
                        throw BuildException(tuple, existing, i, keys, dialectName);
                    }

                    if (duplicates == null)
                    {
                        duplicates = new List<int>();
                    }

                    duplicates.Add(i);
                }
                else
                {
                    firstIndex.Add(tuple, i);
                }
            }

            if (duplicates == null)
            {
                return 0;
            }

            // 保留哪一条：KeepFirst ⇒ 丢掉后面的；KeepLast ⇒ 保留每个键的最后一次出现。
            bool[] drop = new bool[entities.Count];
            if (behavior == DuplicateKeyBehavior.KeepLast)
            {
                // 反向扫一遍：每个键的「最后一次出现」留下，之前的丢掉。
                HashSet<KeyTuple> kept = new HashSet<KeyTuple>(FirstIndexComparer.Instance);
                for (int i = entities.Count - 1; i >= 0; i--)
                {
                    KeyTuple tuple = KeyTuple.Build(entities[i], keys);
                    if (!kept.Add(tuple))
                    {
                        drop[i] = true;
                    }
                }
            }
            else
            {
                for (int i = 0; i < duplicates.Count; i++)
                {
                    drop[duplicates[i]] = true;
                }
            }

            // 单趟压实（O(n)）：把要保留的往前挪，再从尾部一次性截断。
            // 不用「反向 RemoveAt」——那只在尾部删除时才是 O(1)，中间删除每个都要 memmove，
            // 十万行 10% 重复时退化成 O(n²)。实测压实版 10 万行 < 100 ms。
            int write = 0;
            for (int read = 0; read < entities.Count; read++)
            {
                if (!drop[read])
                {
                    entities[write] = entities[read];
                    write++;
                }
            }

            int removed = entities.Count - write;
            while (entities.Count > write)
            {
                entities.RemoveAt(entities.Count - 1);
            }

            return removed;
        }

        private static InvalidOperationException BuildException(
            KeyTuple tuple,
            int firstIndex,
            int secondIndex,
            IList<ColumnInfo> keys,
            string dialectName)
        {
            return new InvalidOperationException(
                "Upsert 的同一批数据里出现重复的冲突键："
                + FormatKey(tuple, keys) + "（第 " + firstIndex + " 条与第 " + secondIndex + " 条，0 基）。"
                + "同一批里两行撞同一个冲突键时，五家数据库的结局并不一致 —— "
                + "SQL Server / Oracle 抛主键冲突，PostgreSQL 抛「cannot affect row a second time」，"
                + "MySQL / SQLite 静默保留最后一条；而且<b>改 BatchSize 会改变结局</b>"
                + "（1000 行/块报错、1 行/块静默取最后）。为避免「同一份代码在不同库/不同批次大小下结果不同」，"
                + "本库默认在构建期就拦下。三条出路："
                + "① 自己先去重（例：list.GroupBy(x => new { x.LotNo, x.Seq }).Select(g => g.Last())）；"
                + "② 明确要「后到的覆盖先到的」⇒ .Config(c => c.DuplicateKeys = DuplicateKeyBehavior.KeepLast)；"
                + "③ 明确要「先到先得」⇒ .Config(c => c.DuplicateKeys = DuplicateKeyBehavior.KeepFirst)。"
                + "方言：" + dialectName + "。");
        }

        private static string FormatKey(KeyTuple tuple, IList<ColumnInfo> keys)
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(", ");
                }

                builder.Append(keys[i].ColumnName).Append('=');
                builder.Append(tuple.Values[i] == null ? "<null>" : tuple.Values[i].ToString());
            }

            return builder.ToString();
        }

        /// <summary>
        /// 冲突键的取值元组。<b>不可变</b>，作为字典键使用。
        /// </summary>
        private sealed class KeyTuple
        {
            internal object[] Values;

            internal static KeyTuple Build(object entity, IList<ColumnInfo> keys)
            {
                object[] values = new object[keys.Count];
                for (int i = 0; i < keys.Count; i++)
                {
                    // 用反射直接读属性：与 Upsert 的取值路径同源（ColumnInfo.Property 已解析好映射）。
                    values[i] = keys[i].Property.GetValue(entity, null);
                }

                KeyTuple tuple = new KeyTuple();
                tuple.Values = values;
                return tuple;
            }
        }

        /// <summary>逐元素 <c>object.Equals</c> 的比较器（值类型 / 字符串 / null 都适用）。</summary>
        private sealed class FirstIndexComparer : IEqualityComparer<KeyTuple>
        {
            internal static readonly FirstIndexComparer Instance = new FirstIndexComparer();

            public bool Equals(KeyTuple x, KeyTuple y)
            {
                if (ReferenceEquals(x, y))
                {
                    return true;
                }

                if (x == null || y == null || x.Values.Length != y.Values.Length)
                {
                    return false;
                }

                for (int i = 0; i < x.Values.Length; i++)
                {
                    if (!object.Equals(x.Values[i], y.Values[i]))
                    {
                        return false;
                    }
                }

                return true;
            }

            public int GetHashCode(KeyTuple obj)
            {
                HashCode hash = new HashCode();
                for (int i = 0; i < obj.Values.Length; i++)
                {
                    hash.Add(obj.Values[i]);
                }

                return hash.ToHashCode();
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Reflection;

namespace WaahDBL.Metadata
{
    /// <summary>
    /// 反射读特性 → <see cref="TableInfo"/>。本类型是"CLR 世界 → 元数据世界"的唯一入口。
    /// </summary>
    public static class EntityMapper
    {
        /// <summary>
        /// 将一个实体类型映射为表元数据。
        /// </summary>
        /// <param name="entityType">实体 CLR 类型。</param>
        /// <returns>构建好的只读表元数据。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="entityType"/> 为 null。</exception>
        /// <exception cref="WaahDBL.NotSupportedException">
        /// 出现以下任一情况：① 显式标了 [Column] 的属性却没有 public setter；
        /// ② 属性类型不在类型白名单内；③ UniqueGroup 分组只剩一列（几乎一定是笔误）。
        /// </exception>
        public static TableInfo Map(Type entityType)
        {
            if (entityType == null)
            {
                throw new ArgumentNullException("entityType");
            }

            TableAttribute tableAttribute =
                (TableAttribute)Attribute.GetCustomAttribute(entityType, typeof(TableAttribute), false);

            string tableName = tableAttribute == null || string.IsNullOrEmpty(tableAttribute.Name)
                ? entityType.Name
                : tableAttribute.Name;

            string schema = tableAttribute == null ? null : tableAttribute.Schema;
            bool readOnly = tableAttribute != null && tableAttribute.ReadOnly;

            List<ColumnInfo> columns = CollectColumns(entityType);
            List<ColumnInfo> primaryKeys = new List<ColumnInfo>();
            List<ColumnInfo> identityColumns = new List<ColumnInfo>();

            for (int i = 0; i < columns.Count; i++)
            {
                ColumnInfo column = columns[i];

                if (column.IsPrimary)
                {
                    primaryKeys.Add(column);
                }

                if (column.IsIdentity)
                {
                    identityColumns.Add(column);
                }
            }

            IList<IList<ColumnInfo>> uniqueConstraints = CollectUniqueConstraints(columns, entityType);

            return new TableInfo(
                entityType,
                tableName,
                schema,
                readOnly,
                columns,
                primaryKeys,
                identityColumns,
                uniqueConstraints);
        }

        private static List<ColumnInfo> CollectColumns(Type entityType)
        {
            List<ColumnInfo> columns = new List<ColumnInfo>();
            PropertyInfo[] properties = entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance);

            // ⚠️ 必须先确定化顺序：GetProperties 的返回顺序在 .NET 上**不保证**
            //    （规范只承诺 unordered），而列顺序直接决定 SELECT 投影顺序、
            //    以及物化时按序号寻址的对应关系——顺序漂移 = 字段串位的静默错乱。
            //    按 MetadataToken 排序等价于"声明顺序"，同一程序集内稳定可复现。
            List<PropertyInfo> ordered = new List<PropertyInfo>(properties);
            ordered.Sort(CompareByDeclarationOrder);

            for (int i = 0; i < ordered.Count; i++)
            {
                PropertyInfo property = ordered[i];

                // 索引器不是列。
                if (property.GetIndexParameters().Length > 0)
                {
                    continue;
                }

                if (!property.CanRead)
                {
                    continue;
                }

                ColumnAttribute attribute =
                    (ColumnAttribute)Attribute.GetCustomAttribute(property, typeof(ColumnAttribute), false);

                if (attribute != null && attribute.IsIgnore)
                {
                    continue;
                }

                // 无 public setter 的属性不进映射。
                // 分层处理：显式标了 [Column] 却不合法 → 抛（不静默）；
                //           未标特性 → 视为计算属性，静默跳过（否则每个 POCO 都要写 IsIgnore）。
                if (property.GetSetMethod(false) == null)
                {
                    if (attribute != null)
                    {
                        throw new NotSupportedException(
                            "属性 " + entityType.Name + "." + property.Name + " 标了 [Column] 但没有 public setter，无法参与映射。"
                            + "两条出路：① 补上 public setter；② 去掉 [Column] 特性（无特性且无 setter 的属性会被当作计算属性自动跳过）。",
                            "Column 映射",
                            null,
                            null);
                    }

                    continue;
                }

                // ★ 有 [ValueConverter] 的属性跳过白名单（D289）。
                //   白名单管的是"能不能直接绑给驱动"；声明了转换器的列**根本不会把原值交给驱动**
                //   —— 写路径在 ParameterCollector 里已经转成了白名单内的形状（如 List<int> → "1,2,3"），
                //   读路径在物化时再转回来。
                //   没有这道豁免，「列表 ↔ CSV」「对象 ↔ JSON」这类**最需要转换的场景**会被白名单
                //   挡在映射期，比原错误更早、更难懂。
                bool hasConverter = property.GetCustomAttribute<ValueConverterAttribute>(true) != null;

                if (!hasConverter && !TypeRegistry.IsSupported(property.PropertyType))
                {
                    throw new NotSupportedException(
                        "属性 " + entityType.Name + "." + property.Name + " 的类型 " + property.PropertyType.Name
                        + " 不在类型白名单内（V15 §2.4 共 12 项：bool/enum/Guid/decimal/DateTime/byte[]/string/int/long/short/double/float，"
                        + "另加 D180 的 TimeSpan/DateTimeOffset、D182 的 DateOnly/TimeOnly 与 D184 的 uint，"
                        + "可空形式自动剥皮）。"
                        + "两条出路：① 改为白名单内的等价类型；② 加 [ValueConverter(typeof(...))] 声明双向转换"
                        + "（D289，适合 List/JSON 等）；③ 用 [Column(IsIgnore = true)] 排除该列，读写在逃生舱里自理。",
                        "类型白名单",
                        null,
                        null);
                }

                columns.Add(new ColumnInfo(property, attribute));
            }

            return columns;
        }

        private static int CompareByDeclarationOrder(PropertyInfo left, PropertyInfo right)
        {
            return left.MetadataToken.CompareTo(right.MetadataToken);
        }

        private static IList<IList<ColumnInfo>> CollectUniqueConstraints(List<ColumnInfo> columns, Type entityType)
        {
            List<IList<ColumnInfo>> constraints = new List<IList<ColumnInfo>>();

            // 单列唯一。
            for (int i = 0; i < columns.Count; i++)
            {
                if (columns[i].IsUnique)
                {
                    constraints.Add(new List<ColumnInfo> { columns[i] });
                }
            }

            // 组合唯一：按 UniqueGroup 分组名聚合。
            Dictionary<string, List<ColumnInfo>> groups = new Dictionary<string, List<ColumnInfo>>(StringComparer.Ordinal);
            for (int i = 0; i < columns.Count; i++)
            {
                ColumnInfo column = columns[i];
                if (string.IsNullOrEmpty(column.UniqueGroup))
                {
                    continue;
                }

                List<ColumnInfo> bucket;
                if (!groups.TryGetValue(column.UniqueGroup, out bucket))
                {
                    bucket = new List<ColumnInfo>();
                    groups.Add(column.UniqueGroup, bucket);
                }

                bucket.Add(column);
            }

            foreach (KeyValuePair<string, List<ColumnInfo>> pair in groups)
            {
                if (pair.Value.Count < 2)
                {
                    throw new NotSupportedException(
                        "实体 " + entityType.Name + " 的唯一分组 \"" + pair.Key + "\" 只落在 1 列上，组合唯一至少需要 2 列。"
                        + "两条出路：① 该分组下补上其余列；② 若本意就是单列唯一，改用 [Column(IsUnique = true)] 并去掉 UniqueGroup。",
                        "组合唯一",
                        null,
                        null);
                }

                constraints.Add(pair.Value);
            }

            return constraints;
        }
    }
}

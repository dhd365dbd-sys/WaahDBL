using System;
using System.Collections.Generic;
using WaahDBL.Metadata;

namespace WaahDBL.Ddl
{
    /// <summary>
    /// 一张表的 DDL 定义（D364）—— <c>db.Ddl.CreateTable(定义)</c> 的输入。
    /// <para>
    /// 两种来源：手写（默认列 / 注释 / 外键都能表达），或用
    /// <see cref="FromEntity{T}"/> 从 <c>[Table]</c> / <c>[Column]</c> 实体生成。
    /// 实体没有声明默认值、注释与外键的位置，所以实体快捷只覆盖
    /// 「列名 / 类型 / 长度 / 精度 / 可空 / 主键 / 自增 / 唯一」。
    /// </para>
    /// </summary>
    public sealed class DdlTable
    {
        /// <summary>表名（裸名）。必填。</summary>
        public string Name { get; set; }

        /// <summary>schema（裸名），可为 null。折叠方言（Oracle / SQLite 单用户布局）由渲染器并进表名。</summary>
        public string Schema { get; set; }

        /// <summary>表注释，可为 null。SQLite 不支持 → 构建期抛。</summary>
        public string Comment { get; set; }

        /// <summary>
        /// 主键约束名。<c>null</c> / 空 = 自动命名 <c>PK_&lt;表名&gt;</c>。
        /// <para>
        /// <b>为什么需要它</b>：事后删主键得知道约束名（<c>DROP CONSTRAINT &lt;名字&gt;</c>），
        /// 自动名在各库形态不同，跨库迁移时靠猜不靠谱。给了名字，五家都按它建。
        /// </para>
        /// <para>
        /// <b>SQLite 是半支持</b>：语法接受 <c>CONSTRAINT 名字 PRIMARY KEY</c>，建表文本里也留着，
        /// 但 SQLite 不支持 <c>ALTER TABLE DROP CONSTRAINT</c>，名字没有兑现的场所。
        /// 本库照渲染（语法合法、不丢信息），文档说明它不可用于后续引用。
        /// </para>
        /// </summary>
        public string PrimaryKeyName { get; set; }

        /// <summary>列定义（按给出顺序渲染）。至少要有一列。</summary>
        public IList<DdlColumn> Columns { get; set; }

        /// <summary>额外的非唯一 / 唯一索引（建表后逐条 <c>CREATE INDEX</c>）。</summary>
        public IList<DdlIndex> Indexes { get; set; }

        /// <summary>组合唯一约束（内联进建表语句）。</summary>
        public IList<DdlUniqueConstraint> UniqueConstraints { get; set; }

        /// <summary>外键（内联进建表语句）。</summary>
        public IList<DdlForeignKey> ForeignKeys { get; set; }

        /// <summary>
        /// 表级检查约束（内联进建表语句，D376）。<b>可命名</b>，是事后按名删 / 改名的前提。
        /// <para>
        /// 与列级 <see cref="DdlColumn.Check"/> 的分工：列级只能引用本列、天然匿名；
        /// 表级能引用多列、可命名。两者可以同时用。
        /// </para>
        /// <para>
        /// <b>多条必须显式命名</b>：默认名是 <c>CK_&lt;表名&gt;</c>，不带序号 ——
        /// 两条都匿名会撞名，构建期抛（不替你编号：一旦固定编号规则就再也改不动）。
        /// </para>
        /// </summary>
        public IList<DdlTableCheckConstraint> CheckConstraints { get; set; }

        /// <summary>构造空定义（集合已初始化，可直接 <c>Columns.Add(…)</c>）。</summary>
        public DdlTable()
        {
            Columns = new List<DdlColumn>();
            Indexes = new List<DdlIndex>();
            UniqueConstraints = new List<DdlUniqueConstraint>();
            ForeignKeys = new List<DdlForeignKey>();
            CheckConstraints = new List<DdlTableCheckConstraint>();
        }

        /// <summary>
        /// 从实体元数据取主键列（D372）：只有标了 <c>IsPrimary</c> 的列才算。
        /// <para>
        /// <b>一列都没有时不能猜</b>「那就用所有列」或「那就用 Id 那一列」—— 猜错会建出一个
        /// 语义完全不同的主键，而且是静默的。这里直接抛。
        /// </para>
        /// <para>
        /// <b>执行门面与脚本门面共用这一份</b>：否则「实体没标主键该报什么错」会在两个出口
        /// 各写一遍，正是 P-01「多出口只修一处」的温床。
        /// </para>
        /// </summary>
        /// <param name="info">实体元数据。</param>
        /// <returns>主键列名（按实体声明顺序）。</returns>
        /// <exception cref="ArgumentException">实体没有任何标 <c>IsPrimary</c> 的列。</exception>
        internal static IList<string> PrimaryKeyColumnsOf(TableInfo info)
        {
            List<string> columns = new List<string>();
            for (int i = 0; i < info.Columns.Count; i++)
            {
                if (info.Columns[i].IsPrimary)
                {
                    columns.Add(info.Columns[i].ColumnName);
                }
            }

            if (columns.Count == 0)
            {
                throw new ArgumentException(
                    "实体 " + info.EntityType.Name + " 没有标 IsPrimary 的列，无法推断要加哪几列的主键。"
                    + "请改用 AddPrimaryKey(表名, 列清单) 显式给出列，或在实体上标 [Column(IsPrimary = true)]。");
            }

            return columns;
        }

        /// <summary>
        /// 由实体元数据生成建表定义（实体快捷）。
        /// <para>
        /// <b>映射口径</b>：取 <see cref="ColumnInfo.ProviderType"/>（转换器之后的存储类型），
        /// <see cref="ColumnInfo.ExplicitDbType"/> 原样带出；长度 / 精度 / 可空 / 主键 / 自增 / 单列唯一
        /// 全部照抄。<b>不生成</b>默认值、注释、索引、外键 —— 实体上本就没有这些声明。
        /// </para>
        /// <para>
        /// 组合唯一（<c>[Column(UniqueGroup = "…")]</c>）转成表级唯一约束；
        /// 单列唯一仍走列的 <see cref="DdlColumn.IsUnique"/>。
        /// </para>
        /// </summary>
        /// <typeparam name="T">带 <c>[Table]</c> 的实体类型。</typeparam>
        /// <returns>可直接交给 <c>db.Ddl.CreateTable</c> 的定义。</returns>
        public static DdlTable FromEntity<T>() where T : class
        {
            TableInfo info = MetadataCache.Get<T>();
            if (info.ReadOnly)
            {
                throw new WaahDBL.NotSupportedException(
                    "实体 " + info.EntityType.Name + " 映射的是只读视图 \"" + info.FullName
                    + "\"（[Table(ReadOnly = true)]），不能作为 DDL 的目标。"
                    + "建表请用真实表实体，或直接构造 DdlTable 定义。",
                    "DDL",
                    null,
                    null);
            }

            DdlTable table = new DdlTable();
            table.Name = info.TableName;
            table.Schema = info.Schema;

            for (int i = 0; i < info.Columns.Count; i++)
            {
                ColumnInfo column = info.Columns[i];
                DdlColumn ddlColumn = new DdlColumn();
                ddlColumn.Name = column.ColumnName;
                ddlColumn.ClrType = column.ProviderType;
                ddlColumn.DbType = column.ExplicitDbType;
                ddlColumn.IsNullable = column.IsNullable;
                ddlColumn.IsPrimary = column.IsPrimary;
                ddlColumn.IsIdentity = column.IsIdentity;
                ddlColumn.IsUnique = column.IsUnique;
                ddlColumn.Length = column.Length;
                ddlColumn.Precision = column.Precision;
                ddlColumn.Scale = column.Scale;
                ddlColumn.StoreTimeSpanAsTime = column.StoreTimeSpanAsTime;
                table.Columns.Add(ddlColumn);
            }

            for (int i = 0; i < info.UniqueConstraints.Count; i++)
            {
                IList<ColumnInfo> group = info.UniqueConstraints[i];

                // 单列唯一已在 Column.IsUnique 上表达，重复加会渲染出两条同样的约束。
                if (group.Count < 2)
                {
                    continue;
                }

                DdlUniqueConstraint unique = new DdlUniqueConstraint();
                unique.Columns = new List<string>(group.Count);
                for (int j = 0; j < group.Count; j++)
                {
                    unique.Columns.Add(group[j].ColumnName);
                }

                table.UniqueConstraints.Add(unique);
            }

            return table;
        }
    }
}

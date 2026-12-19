using System;
using System.Collections.Generic;
using System.Reflection;

namespace WaahDBL.Metadata
{
    /// <summary>
    /// 单个实体的完整元数据模型（构建产物，全部只读）。
    /// <para>
    /// 结构对应 V15 §2.2：TableName/Schema → Columns → PrimaryKey[] →
    /// UniqueConstraints[] → IdentityColumn? → IsReadOnly?。
    /// </para>
    /// </summary>
    public sealed class TableInfo
    {
        /// <summary>实体 CLR 类型。</summary>
        public Type EntityType { get; private set; }

        /// <summary>表名。</summary>
        public string TableName { get; private set; }

        /// <summary>架构前缀，可为 null。</summary>
        public string Schema { get; private set; }

        /// <summary>是否只读（视图）。为 true 时一切 DML 构建期抛。</summary>
        public bool ReadOnly { get; private set; }

        /// <summary>参与映射的列（已剔除 IsIgnore / 计算属性 / 索引器）。</summary>
        public IReadOnlyList<ColumnInfo> Columns { get; private set; }

        /// <summary>
        /// 主键列集合。**允许复合主键**（工厂表典型形态：<c>lot_no + seq</c>），
        /// 也可为空（无主键实体在只读查询下合法）。
        /// </summary>
        public IList<ColumnInfo> PrimaryKeys { get; private set; }

        /// <summary>自增列集合（正常 0 或 1 个，留集合形态以容纳复合自增的罕见方言）。</summary>
        public IList<ColumnInfo> IdentityColumns { get; private set; }

        /// <summary>
        /// 唯一约束清单。单列唯一与组合唯一在此统一表达——
        /// 消费者只有一个：Upsert 的冲突键校验 + PG conflict target（V15 §2.1）。
        /// </summary>
        public IList<IList<ColumnInfo>> UniqueConstraints { get; private set; }

        /// <summary>
        /// 带架构前缀的展示名（<b>诊断文本，不是 SQL</b>）。
        /// <para>
        /// 消费者只有错误消息（<c>QueryBuilder</c> / <c>MultiTableQueryBuilder</c> 的「你写的是哪张表」）。
        /// ★ <b>不要拿它去拼 SQL</b>：它不看 <c>ISchemaCollapseDialect</c>，
        /// 折叠方言（Oracle / SQLite 单用户布局）上会拼出 <c>"schema"."t"</c> 而不是 <c>"schema_t"</c>。
        /// SQL 渲染一律走 <c>QualifiedTableName.Render</c>（P49 收口）。
        /// </para>
        /// </summary>
        public string FullName
        {
            get { return string.IsNullOrEmpty(Schema) ? TableName : Schema + "." + TableName; }
        }

        /// <summary>
        /// 由 Metadata 层构造。
        /// </summary>
        /// <param name="entityType">实体类型。</param>
        /// <param name="tableName">表名。</param>
        /// <param name="schema">架构前缀，可为 null。</param>
        /// <param name="readOnly">是否只读。</param>
        /// <param name="columns">列集合。</param>
        /// <param name="primaryKeys">主键列集合。</param>
        /// <param name="identityColumns">自增列集合。</param>
        /// <param name="uniqueConstraints">唯一约束清单。</param>
        internal TableInfo(
            Type entityType,
            string tableName,
            string schema,
            bool readOnly,
            IReadOnlyList<ColumnInfo> columns,
            IList<ColumnInfo> primaryKeys,
            IList<ColumnInfo> identityColumns,
            IList<IList<ColumnInfo>> uniqueConstraints)
        {
            EntityType = entityType;
            TableName = tableName;
            Schema = schema;
            ReadOnly = readOnly;
            Columns = columns;
            PrimaryKeys = primaryKeys;
            IdentityColumns = identityColumns;
            UniqueConstraints = uniqueConstraints;
        }

        /// <summary>
        /// 按 CLR 属性名查找列。表达式翻译时 lambda 访问的是属性名，
        /// 这里完成"属性名 → 列元数据"的唯一入口转换。
        /// </summary>
        /// <param name="propertyName">CLR 属性名。</param>
        /// <returns>找到返回列元数据，否则返回 null。</returns>
        public ColumnInfo FindColumn(string propertyName)
        {
            if (string.IsNullOrEmpty(propertyName))
            {
                return null;
            }

            for (int i = 0; i < Columns.Count; i++)
            {
                if (Columns[i].PropertyName == propertyName)
                {
                    return Columns[i];
                }
            }

            return null;
        }

        /// <summary>
        /// 返回表名。
        /// </summary>
        /// <returns>完整表名。</returns>
        public override string ToString()
        {
            return FullName;
        }

        /// <summary>
        /// 为「投影类型」构造表元数据（子查询 JOIN 的右表，主计划 §4.3.4）。
        /// <para>
        /// 投影类型不是物理表：TableName/Schema 无意义（渲染走 FromNode.SubQuery），
        /// 只有 Columns（属性名 → 列名恒等）被表达式翻译器用于「<c>t.Amount</c> → 子查询列别名」的绑定。
        /// </para>
        /// </summary>
        /// <param name="projectionType">投影类型（匿名类型或 DTO）。</param>
        /// <returns>只含列集合的投影表元数据。</returns>
        internal static TableInfo ForProjection(Type projectionType)
        {
            PropertyInfo[] props = projectionType.GetProperties(BindingFlags.Public | BindingFlags.Instance);

            List<ColumnInfo> columns = new List<ColumnInfo>(props.Length);
            for (int i = 0; i < props.Length; i++)
            {
                columns.Add(ColumnInfo.ForProjection(props[i]));
            }

            return new TableInfo(
                projectionType,
                projectionType.Name,
                null,
                true,
                columns,
                new List<ColumnInfo>(),
                new List<ColumnInfo>(),
                new List<IList<ColumnInfo>>());
        }
    }
}

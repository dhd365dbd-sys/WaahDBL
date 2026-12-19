namespace WaahDBL.Ddl
{
    /// <summary>
    /// <b>从数据库目录读出的一列</b>（D365）。字段全部来自数据字典 / <c>PRAGMA</c>，
    /// 不是本库的建表映射结果。
    /// </summary>
    public sealed class TableColumnDefinition
    {
        /// <summary>列名（数据字典原文）。</summary>
        public string Name { get; private set; }

        /// <summary>列顺序（1 起）。</summary>
        public int Ordinal { get; private set; }

        /// <summary>
        /// 完整类型文本，尽量带修饰符（如 <c>nvarchar(50)</c> / <c>NUMBER(18,2)</c> /
        /// <c>character varying(50)</c>）。SQLite 返回声明类型原文（可能为空串）。
        /// </summary>
        public string DataType { get; private set; }

        /// <summary>基础类型名（如 <c>nvarchar</c> / <c>NUMBER</c> / <c>numeric</c>）。</summary>
        public string TypeName { get; private set; }

        /// <summary>
        /// 字符 / 二进制长度。<c>null</c> = 不适用或目录未给；
        /// <c>-1</c> = 无上限（SQL Server 的 <c>max</c>）。
        /// </summary>
        public int? Length { get; private set; }

        /// <summary>数值精度。<c>null</c> = 不适用或目录未给。</summary>
        public int? Precision { get; private set; }

        /// <summary>小数位数。<c>null</c> = 不适用或目录未给。</summary>
        public int? Scale { get; private set; }

        /// <summary>是否可空。</summary>
        public bool IsNullable { get; private set; }

        /// <summary>是否参与主键（复合主键的每一列都为 true）。</summary>
        public bool IsPrimary { get; private set; }

        /// <summary>
        /// 是否自增。
        /// <para>
        /// SQLite 的口径：<c>INTEGER PRIMARY KEY</c>（含 <c>AUTOINCREMENT</c>）即视为自增 ——
        /// 省略该列插入时数据库会自动生成 rowid 值。
        /// </para>
        /// </summary>
        public bool IsIdentity { get; private set; }

        /// <summary>
        /// 是否<b>单列唯一</b>。组合唯一不置此位，见
        /// <see cref="TableDefinition.UniqueConstraints"/>。
        /// </summary>
        public bool IsUnique { get; private set; }

        /// <summary>默认值原文（各方言目录给出的文本，未做跨方言归一）；没有则为 null。</summary>
        public string DefaultValue { get; private set; }

        /// <summary>列注释；方言不支持注释（SQLite）或未设置时为 null。</summary>
        public string Comment { get; private set; }

        internal TableColumnDefinition(
            string name,
            int ordinal,
            string dataType,
            string typeName,
            int? length,
            int? precision,
            int? scale,
            bool isNullable,
            bool isPrimary,
            bool isIdentity,
            bool isUnique,
            string defaultValue,
            string comment)
        {
            Name = name;
            Ordinal = ordinal;
            DataType = dataType;
            TypeName = typeName;
            Length = length;
            Precision = precision;
            Scale = scale;
            IsNullable = isNullable;
            IsPrimary = isPrimary;
            IsIdentity = isIdentity;
            IsUnique = isUnique;
            DefaultValue = defaultValue;
            Comment = comment;
        }

        /// <summary>返回列名。</summary>
        public override string ToString()
        {
            return Name;
        }
    }
}

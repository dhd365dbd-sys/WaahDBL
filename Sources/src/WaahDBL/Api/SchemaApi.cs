using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Ddl;
using WaahDBL.Dialect;
using WaahDBL.Schema;

namespace WaahDBL
{
    /// <summary>
    /// <b>数据库结构检查门面</b>（D366）：<c>db.Schema.TableExists(…)</c> /
    /// <c>GetColumns(…)</c> / <c>GetIndexes(…)</c> / <c>CompareEntity&lt;T&gt;()</c>。
    /// <para>
    /// <b>只读</b>：本对象不发出任。DDL。建。/ 删表 / 加列 / 建索引仍然走 <c>db.Ddl</c>。
    /// 结构比对（<see cref="CompareEntity{T}"/>）<b>只报告差异，不修改数据库</b>。
    /// </para>
    /// <para>
    /// <b>第一期范。</b>：普通表（视图不参与 <c>TableExists</c> / 索引读取）；列、主键、自增。
    /// 表注释、手工索引的读取；实体比对只比列（类。/ 可空 / 自增 / 单列唯一）、主键、索引。
    /// 默认值、外键、检查约束、组合唯一约束暂不比对。
    /// </para>
    /// <para>
    /// 本对象只持有 Context 引用，<b>共用同一连接与事务</b>；Context 释放后再调用会抛。
    /// </para>
    /// </summary>
    public sealed class SchemaApi
    {
        private readonly WaahDBLContext _context;

        internal SchemaApi(WaahDBLContext context)
        {
            _context = context;
        }

        // ───────────────────────── 表存在。─────────────────────────

        /// <summary>按名字判断<b>基础表</b>是否存在（视图返回 false）。</summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="schema">schema / 库名；null = 当前默认 schema。</param>
        /// <returns>存在返回 true。</returns>
        public bool TableExists(string table, string schema = null)
        {
            if (string.IsNullOrEmpty(table))
            {
                throw new ArgumentException("表名不能为空。", "table");
            }

            _context.ThrowIfDisposed();
            DdlApi.PhysicalTarget target = _context.Ddl.ResolvePhysicalTarget(schema, table);
            return TableExists(target);
        }

        /// <summary>按实体类型判断其映射的基础表是否存在（视图实体返回 false）。</summary>
        /// <typeparam name="T">。<c>[Table]</c> 的实体。</typeparam>
        public bool TableExists<T>() where T : class
        {
            _context.ThrowIfDisposed();
            DdlApi.PhysicalTarget target = _context.Ddl.ResolvePhysicalEntityTarget(typeof(T));
            return TableExists(target);
        }

        /// <summary><see cref="TableExists(string, string)"/> 的异步版。</summary>
        public Task<bool> TableExistsAsync(
            string table, string schema = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrEmpty(table))
            {
                throw new ArgumentException("表名不能为空。", "table");
            }

            _context.ThrowIfDisposed();
            DdlApi.PhysicalTarget target = _context.Ddl.ResolvePhysicalTarget(schema, table);
            return TableExistsAsync(target, cancellationToken);
        }

        /// <summary><see cref="TableExists{T}()"/> 的异步版。</summary>
        public Task<bool> TableExistsAsync<T>(
            CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            _context.ThrowIfDisposed();
            DdlApi.PhysicalTarget target = _context.Ddl.ResolvePhysicalEntityTarget(typeof(T));
            return TableExistsAsync(target, cancellationToken);
        }

        // ───────────────────────── 。─────────────────────────

        /// <summary>读全部列（按数据库列顺序）。表不存在时抛。</summary>
        public IReadOnlyList<TableColumnDefinition> GetColumns(string table, string schema = null)
        {
            return GetRequiredTable(table, schema).Columns;
        }

        /// <summary>按实体读全部列（按数据库列顺序）。</summary>
        public IReadOnlyList<TableColumnDefinition> GetColumns<T>() where T : class
        {
            _context.ThrowIfDisposed();
            return _context.Ddl.GetTable<T>().Columns;
        }

        /// <summary>按名字读一列；列不存在时抛。</summary>
        public TableColumnDefinition GetColumn(string table, string column, string schema = null)
        {
            if (string.IsNullOrEmpty(column))
            {
                throw new ArgumentException("表名不能为空。", "column");
            }

            return RequireColumn(GetRequiredTable(table, schema), column);
        }

        /// <summary>按实体读一列；列不存在时抛。</summary>
        public TableColumnDefinition GetColumn<T>(string column) where T : class
        {
            if (string.IsNullOrEmpty(column))
            {
                throw new ArgumentException("表名不能为空。", "column");
            }

            _context.ThrowIfDisposed();
            return RequireColumn(_context.Ddl.GetTable<T>(), column);
        }

        /// <summary>判断列是否存在；表不存在时返。false。</summary>
        public bool ColumnExists(string table, string column, string schema = null)
        {
            if (string.IsNullOrEmpty(column))
            {
                throw new ArgumentException("表名不能为空。", "column");
            }

            if (!TableExists(table, schema))
            {
                return false;
            }

            return GetRequiredTable(table, schema).FindColumn(column) != null;
        }

        /// <summary>按实体判断列是否存在；实体映射的表不存在时返。false。</summary>
        public bool ColumnExists<T>(string column) where T : class
        {
            if (string.IsNullOrEmpty(column))
            {
                throw new ArgumentException("表名不能为空。", "column");
            }

            if (!TableExists<T>())
            {
                return false;
            }

            _context.ThrowIfDisposed();
            return _context.Ddl.GetTable<T>().FindColumn(column) != null;
        }

        /// <summary>读主键列名（按主键里的顺序）；无主键返回空列表。</summary>
        public IReadOnlyList<string> GetPrimaryKeys(string table, string schema = null)
        {
            return GetRequiredTable(table, schema).PrimaryKey;
        }

        /// <summary>按实体读主键列名（按主键里的顺序）；无主键返回空列表。</summary>
        public IReadOnlyList<string> GetPrimaryKeys<T>() where T : class
        {
            _context.ThrowIfDisposed();
            return _context.Ddl.GetTable<T>().PrimaryKey;
        }

        /// <summary>读自增列名（按列顺序）；没有自增列返回空列表。</summary>
        public IReadOnlyList<string> GetIdentityColumns(string table, string schema = null)
        {
            return CollectIdentityColumns(GetRequiredTable(table, schema));
        }

        /// <summary>按实体读自增列名（按列顺序）；没有自增列返回空列表。</summary>
        public IReadOnlyList<string> GetIdentityColumns<T>() where T : class
        {
            _context.ThrowIfDisposed();
            return CollectIdentityColumns(_context.Ddl.GetTable<T>());
        }

        /// <summary>读表注释；没有注释或方言不支持（SQLite）时返回 null。</summary>
        public string GetTableComment(string table, string schema = null)
        {
            return GetRequiredTable(table, schema).Comment;
        }

        /// <summary>按实体读表注释；没有注释或方言不支持（SQLite）时返回 null。</summary>
        public string GetTableComment<T>() where T : class
        {
            _context.ThrowIfDisposed();
            return _context.Ddl.GetTable<T>().Comment;
        }

        // ───────────────────────── 索引 ─────────────────────────

        /// <summary>
        /// 读手工创建的普通 / 唯一索引（含部分索引、表达式索引与 MySQL 前缀索引，D390）。
        /// 不含主键与约束背书索引。表不存在时抛；视图返回空列表。
        /// <para>
        /// Oracle 的 <c>DESC</c> 索引与函数索引登记为 <c>FUNCTION-BASED NORMAL</c>：
        /// D390 起都能读到 —— 前者还原为列键 + <see cref="TableIndexColumnDefinition.Descending"/>，
        /// 后者读进 <see cref="TableIndexColumnDefinition.Expression"/>。
        /// SQLite 的表达式键读不回表达式原文（<c>Expression</c> 与 <c>Name</c> 均为 null）。
        /// </para>
        /// </summary>
        public IList<TableIndexDefinition> GetIndexes(string table, string schema = null)
        {
            GetRequiredTable(table, schema);
            DdlApi.PhysicalTarget target = _context.Ddl.ResolvePhysicalTarget(schema, table);
            return ReadIndexes(target);
        }

        /// <summary>按实体读手工索引；实体映射的表不存在时抛。</summary>
        public IList<TableIndexDefinition> GetIndexes<T>() where T : class
        {
            _context.ThrowIfDisposed();
            _context.Ddl.GetTable<T>();
            DdlApi.PhysicalTarget target = _context.Ddl.ResolvePhysicalEntityTarget(typeof(T));
            return ReadIndexes(target);
        }

        /// <summary>按名字读一个索引；索引不存在时抛。</summary>
        public TableIndexDefinition GetIndex(string table, string index, string schema = null)
        {
            if (string.IsNullOrEmpty(index))
            {
                throw new ArgumentException("索引名不能为空。", "index");
            }

            return RequireIndex(GetIndexes(table, schema), index);
        }

        /// <summary>按实体读一个索引；索引不存在时抛。</summary>
        public TableIndexDefinition GetIndex<T>(string index) where T : class
        {
            if (string.IsNullOrEmpty(index))
            {
                throw new ArgumentException("索引名不能为空。", "index");
            }

            return RequireIndex(GetIndexes<T>(), index);
        }

        /// <summary>读索引的键列（按索引里的顺序）。</summary>
        public IReadOnlyList<TableIndexColumnDefinition> GetIndexColumns(
            string table, string index, string schema = null)
        {
            return GetIndex(table, index, schema).Columns;
        }

        /// <summary>按实体读索引的键列（按索引里的顺序）。</summary>
        public IReadOnlyList<TableIndexColumnDefinition> GetIndexColumns<T>(string index) where T : class
        {
            return GetIndex<T>(index).Columns;
        }

        /// <summary>判断索引是否存在；表不存在时返回 false。</summary>
        public bool IndexExists(string table, string index, string schema = null)
        {
            if (string.IsNullOrEmpty(index))
            {
                throw new ArgumentException("索引名不能为空。", "index");
            }

            if (!TableExists(table, schema))
            {
                return false;
            }

            return FindIndex(GetIndexes(table, schema), index) != null;
        }

        /// <summary>按实体判断索引是否存在；实体映射的表不存在时返回 false。</summary>
        public bool IndexExists<T>(string index) where T : class
        {
            if (string.IsNullOrEmpty(index))
            {
                throw new ArgumentException("索引名不能为空。", "index");
            }

            if (!TableExists<T>())
            {
                return false;
            }

            return FindIndex(GetIndexes<T>(), index) != null;
        }

        // ───────────────────────── 异步读取 ─────────────────────────

        /// <summary><see cref="GetColumns(string, string)"/> 的异步版。</summary>
        public async Task<IReadOnlyList<TableColumnDefinition>> GetColumnsAsync(
            string table, string schema = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            TableDefinition definition = await GetRequiredTableAsync(
                table, schema, cancellationToken).ConfigureAwait(false);
            return definition.Columns;
        }

        /// <summary><see cref="GetColumns{T}()"/> 的异步版。</summary>
        public async Task<IReadOnlyList<TableColumnDefinition>> GetColumnsAsync<T>(
            CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            _context.ThrowIfDisposed();
            TableDefinition definition = await _context.Ddl.GetTableAsync<T>(cancellationToken)
                .ConfigureAwait(false);
            return definition.Columns;
        }

        /// <summary><see cref="GetColumn(string, string, string)"/> 的异步版。</summary>
        public async Task<TableColumnDefinition> GetColumnAsync(
            string table, string column, string schema = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrEmpty(column))
            {
                throw new ArgumentException("表名不能为空。", "column");
            }

            TableDefinition definition = await GetRequiredTableAsync(
                table, schema, cancellationToken).ConfigureAwait(false);
            return RequireColumn(definition, column);
        }

        /// <summary><see cref="GetColumn{T}(string)"/> 的异步版。</summary>
        public async Task<TableColumnDefinition> GetColumnAsync<T>(
            string column, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            if (string.IsNullOrEmpty(column))
            {
                throw new ArgumentException("表名不能为空。", "column");
            }

            _context.ThrowIfDisposed();
            TableDefinition definition = await _context.Ddl.GetTableAsync<T>(cancellationToken)
                .ConfigureAwait(false);
            return RequireColumn(definition, column);
        }

        /// <summary><see cref="ColumnExists(string, string, string)"/> 的异步版。</summary>
        public async Task<bool> ColumnExistsAsync(
            string table, string column, string schema = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrEmpty(column))
            {
                throw new ArgumentException("表名不能为空。", "column");
            }

            if (!await TableExistsAsync(table, schema, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            TableDefinition definition = await GetRequiredTableAsync(
                table, schema, cancellationToken).ConfigureAwait(false);
            return definition.FindColumn(column) != null;
        }

        /// <summary><see cref="ColumnExists{T}(string)"/> 的异步版。</summary>
        public async Task<bool> ColumnExistsAsync<T>(
            string column, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            if (string.IsNullOrEmpty(column))
            {
                throw new ArgumentException("表名不能为空。", "column");
            }

            if (!await TableExistsAsync<T>(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            _context.ThrowIfDisposed();
            TableDefinition definition = await _context.Ddl.GetTableAsync<T>(cancellationToken)
                .ConfigureAwait(false);
            return definition.FindColumn(column) != null;
        }

        /// <summary><see cref="GetPrimaryKeys(string, string)"/> 的异步版。</summary>
        public async Task<IReadOnlyList<string>> GetPrimaryKeysAsync(
            string table, string schema = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            TableDefinition definition = await GetRequiredTableAsync(
                table, schema, cancellationToken).ConfigureAwait(false);
            return definition.PrimaryKey;
        }

        /// <summary><see cref="GetPrimaryKeys{T}()"/> 的异步版。</summary>
        public async Task<IReadOnlyList<string>> GetPrimaryKeysAsync<T>(
            CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            _context.ThrowIfDisposed();
            TableDefinition definition = await _context.Ddl.GetTableAsync<T>(cancellationToken)
                .ConfigureAwait(false);
            return definition.PrimaryKey;
        }

        /// <summary><see cref="GetIdentityColumns(string, string)"/> 的异步版。</summary>
        public async Task<IReadOnlyList<string>> GetIdentityColumnsAsync(
            string table, string schema = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            TableDefinition definition = await GetRequiredTableAsync(
                table, schema, cancellationToken).ConfigureAwait(false);
            return CollectIdentityColumns(definition);
        }

        /// <summary><see cref="GetIdentityColumns{T}()"/> 的异步版。</summary>
        public async Task<IReadOnlyList<string>> GetIdentityColumnsAsync<T>(
            CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            _context.ThrowIfDisposed();
            TableDefinition definition = await _context.Ddl.GetTableAsync<T>(cancellationToken)
                .ConfigureAwait(false);
            return CollectIdentityColumns(definition);
        }

        /// <summary><see cref="GetTableComment(string, string)"/> 的异步版。</summary>
        public async Task<string> GetTableCommentAsync(
            string table, string schema = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            TableDefinition definition = await GetRequiredTableAsync(
                table, schema, cancellationToken).ConfigureAwait(false);
            return definition.Comment;
        }

        /// <summary><see cref="GetTableComment{T}()"/> 的异步版。</summary>
        public async Task<string> GetTableCommentAsync<T>(
            CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            _context.ThrowIfDisposed();
            TableDefinition definition = await _context.Ddl.GetTableAsync<T>(cancellationToken)
                .ConfigureAwait(false);
            return definition.Comment;
        }

        /// <summary><see cref="GetIndexes(string, string)"/> 的异步版。</summary>
        public async Task<IList<TableIndexDefinition>> GetIndexesAsync(
            string table, string schema = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            await GetRequiredTableAsync(table, schema, cancellationToken).ConfigureAwait(false);
            DdlApi.PhysicalTarget target = _context.Ddl.ResolvePhysicalTarget(schema, table);
            return await ReadIndexesAsync(target, cancellationToken).ConfigureAwait(false);
        }

        /// <summary><see cref="GetIndexes{T}()"/> 的异步版。</summary>
        public async Task<IList<TableIndexDefinition>> GetIndexesAsync<T>(
            CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            _context.ThrowIfDisposed();
            await _context.Ddl.GetTableAsync<T>(cancellationToken).ConfigureAwait(false);
            DdlApi.PhysicalTarget target = _context.Ddl.ResolvePhysicalEntityTarget(typeof(T));
            return await ReadIndexesAsync(target, cancellationToken).ConfigureAwait(false);
        }

        /// <summary><see cref="GetIndex(string, string, string)"/> 的异步版。</summary>
        public async Task<TableIndexDefinition> GetIndexAsync(
            string table, string index, string schema = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrEmpty(index))
            {
                throw new ArgumentException("索引名不能为空。", "index");
            }

            IList<TableIndexDefinition> indexes = await GetIndexesAsync(
                table, schema, cancellationToken).ConfigureAwait(false);
            return RequireIndex(indexes, index);
        }

        /// <summary><see cref="GetIndex{T}(string)"/> 的异步版。</summary>
        public async Task<TableIndexDefinition> GetIndexAsync<T>(
            string index, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            if (string.IsNullOrEmpty(index))
            {
                throw new ArgumentException("索引名不能为空。", "index");
            }

            IList<TableIndexDefinition> indexes = await GetIndexesAsync<T>(cancellationToken)
                .ConfigureAwait(false);
            return RequireIndex(indexes, index);
        }

        /// <summary><see cref="GetIndexColumns(string, string, string)"/> 的异步版。</summary>
        public async Task<IReadOnlyList<TableIndexColumnDefinition>> GetIndexColumnsAsync(
            string table, string index, string schema = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            TableIndexDefinition definition = await GetIndexAsync(
                table, index, schema, cancellationToken).ConfigureAwait(false);
            return definition.Columns;
        }

        /// <summary><see cref="GetIndexColumns{T}(string)"/> 的异步版。</summary>
        public async Task<IReadOnlyList<TableIndexColumnDefinition>> GetIndexColumnsAsync<T>(
            string index, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            TableIndexDefinition definition = await GetIndexAsync<T>(index, cancellationToken)
                .ConfigureAwait(false);
            return definition.Columns;
        }

        /// <summary><see cref="IndexExists(string, string, string)"/> 的异步版。</summary>
        public async Task<bool> IndexExistsAsync(
            string table, string index, string schema = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrEmpty(index))
            {
                throw new ArgumentException("索引名不能为空。", "index");
            }

            if (!await TableExistsAsync(table, schema, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            IList<TableIndexDefinition> indexes = await GetIndexesAsync(
                table, schema, cancellationToken).ConfigureAwait(false);
            return FindIndex(indexes, index) != null;
        }

        /// <summary><see cref="IndexExists{T}(string)"/> 的异步版。</summary>
        public async Task<bool> IndexExistsAsync<T>(
            string index, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            if (string.IsNullOrEmpty(index))
            {
                throw new ArgumentException("索引名不能为空。", "index");
            }

            if (!await TableExistsAsync<T>(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            IList<TableIndexDefinition> indexes = await GetIndexesAsync<T>(cancellationToken)
                .ConfigureAwait(false);
            return FindIndex(indexes, index) != null;
        }

        // ───────────────────────── 实体比对 ─────────────────────────

        /// <summary>
        /// 把实体映射的期望结构<see cref="DdlTable.FromEntity{T}"/>）与数据库实际结构比对。
        /// <para>
        /// <b>只报告，不修改数据库。</b>列比较类。/ 可空 / 自增 / 单列唯一；主键比较列与顺序；
        /// 索引只在 <see cref="SchemaCompareOptions.Indexes"/> 。null 时比较（实体没有索引声明）。
        /// 索引比较覆盖名字 / 唯一。/ 列顺序，<b>不比。ASC/DESC</b> —。<see cref="DdlIndex"/>
        /// 目前没有方向表达；实际方向仍可从 <see cref="SchemaComparison.ActualIndexes"/> 读到。
        /// </para>
        /// </summary>
        /// <typeparam name="T">。<c>[Table]</c> 的实体（只读视图实体不支持）。</typeparam>
        /// <param name="options">比较口径；null = 默认（不比较索引）。</param>
        /// <returns>只读比对结果。</returns>
        public SchemaComparison CompareEntity<T>(SchemaCompareOptions options = null) where T : class
        {
            _context.ThrowIfDisposed();
            DdlTable desired = DdlTable.FromEntity<T>();
            TableDefinition actual = _context.Ddl.GetTable<T>();
            DdlApi.PhysicalTarget target = _context.Ddl.ResolvePhysicalEntityTarget(typeof(T));
            List<TableIndexDefinition> actualIndexes = ReadIndexes(target);
            return BuildComparison(desired, actual, actualIndexes, options);
        }

        /// <summary><see cref="CompareEntity{T}(SchemaCompareOptions)"/> 的异步版。</summary>
        public async Task<SchemaComparison> CompareEntityAsync<T>(
            SchemaCompareOptions options = null,
            CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            _context.ThrowIfDisposed();
            DdlTable desired = DdlTable.FromEntity<T>();
            TableDefinition actual = await _context.Ddl.GetTableAsync<T>(cancellationToken)
                .ConfigureAwait(false);
            DdlApi.PhysicalTarget target = _context.Ddl.ResolvePhysicalEntityTarget(typeof(T));
            List<TableIndexDefinition> actualIndexes = await ReadIndexesAsync(target, cancellationToken)
                .ConfigureAwait(false);
            return BuildComparison(desired, actual, actualIndexes, options);
        }

        // ───────────────────────── 存在性执。─────────────────────────

        private bool TableExists(DdlApi.PhysicalTarget target)
        {
            IDdlExistenceDialect dialect = DdlCapabilityGuard.EnsureExistenceUsable(_context.Dialect);
            DdlIntrospectionPlan plan = dialect.RenderTableExistsQuery(target.Schema, target.Name);
            ParameterSpec[] parameters = DdlApi.ToArray(plan.Parameters);

            using (DbDataReader reader = _context.Ado.ExecuteReader(
                CommandType.Text, plan.Sql, plan.ConfigureCommand, parameters))
            {
                return reader.Read();
            }
        }

        private async Task<bool> TableExistsAsync(
            DdlApi.PhysicalTarget target, CancellationToken cancellationToken)
        {
            IDdlExistenceDialect dialect = DdlCapabilityGuard.EnsureExistenceUsable(_context.Dialect);
            DdlIntrospectionPlan plan = dialect.RenderTableExistsQuery(target.Schema, target.Name);
            ParameterSpec[] parameters = DdlApi.ToArray(plan.Parameters);

            using (DbDataReader reader = await _context.Ado.ExecuteReaderAsync(
                CommandType.Text, plan.Sql, cancellationToken, plan.ConfigureCommand, parameters)
                .ConfigureAwait(false))
            {
                return await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        // ───────────────────────── 索引读取 ─────────────────────────

        private List<TableIndexDefinition> ReadIndexes(DdlApi.PhysicalTarget target)
        {
            IDdlIndexIntrospectionDialect dialect =
                DdlCapabilityGuard.EnsureIndexIntrospectionUsable(_context.Dialect);
            DdlIntrospectionPlan plan = dialect.RenderIndexQuery(
                target.Schema, new List<string> { target.Name });
            ParameterSpec[] parameters = DdlApi.ToArray(plan.Parameters);
            List<RawIndexRow> rows = new List<RawIndexRow>();

            using (DbDataReader reader = _context.Ado.ExecuteReader(
                CommandType.Text, plan.Sql, plan.ConfigureCommand, parameters))
            {
                IndexRowOrdinals ordinals = IndexRowOrdinals.From(reader);
                while (reader.Read())
                {
                    rows.Add(ReadRawIndexRow(reader, ordinals));
                }
            }

            return BuildIndexes(rows);
        }

        private async Task<List<TableIndexDefinition>> ReadIndexesAsync(
            DdlApi.PhysicalTarget target, CancellationToken cancellationToken)
        {
            IDdlIndexIntrospectionDialect dialect =
                DdlCapabilityGuard.EnsureIndexIntrospectionUsable(_context.Dialect);
            DdlIntrospectionPlan plan = dialect.RenderIndexQuery(
                target.Schema, new List<string> { target.Name });
            ParameterSpec[] parameters = DdlApi.ToArray(plan.Parameters);
            List<RawIndexRow> rows = new List<RawIndexRow>();

            using (DbDataReader reader = await _context.Ado.ExecuteReaderAsync(
                CommandType.Text, plan.Sql, cancellationToken, plan.ConfigureCommand, parameters)
                .ConfigureAwait(false))
            {
                IndexRowOrdinals ordinals = IndexRowOrdinals.From(reader);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    rows.Add(ReadRawIndexRow(reader, ordinals));
                }
            }

            return BuildIndexes(rows);
        }

        /// <summary>
        /// 索引结果集的列序号（D390，与 <c>ForeignKeyOrdinals</c> 同一处理方式）：
        /// 同步 / 异步两条读器共用一份映射，加列时不会只漏异步。
        /// </summary>
        private sealed class IndexRowOrdinals
        {
            internal int Name;
            internal int Unique;
            internal int Ordinal;
            internal int Column;
            internal int Descending;
            internal int Filter;
            internal int Expression;
            internal int PrefixLength;

            internal static IndexRowOrdinals From(DbDataReader reader)
            {
                IndexRowOrdinals ordinals = new IndexRowOrdinals();
                ordinals.Name = DdlApi.RequireOrdinal(reader, "index_name");
                ordinals.Unique = DdlApi.RequireOrdinal(reader, "is_unique");
                ordinals.Ordinal = DdlApi.RequireOrdinal(reader, "ordinal");
                ordinals.Column = DdlApi.RequireOrdinal(reader, "column_name");
                ordinals.Descending = DdlApi.RequireOrdinal(reader, "is_descending");
                ordinals.Filter = DdlApi.RequireOrdinal(reader, "filter_expression");
                ordinals.Expression = DdlApi.RequireOrdinal(reader, "expression");
                ordinals.PrefixLength = DdlApi.RequireOrdinal(reader, "prefix_length");
                return ordinals;
            }
        }

        private static RawIndexRow ReadRawIndexRow(DbDataReader reader, IndexRowOrdinals o)
        {
            RawIndexRow row = new RawIndexRow();
            row.Name = DdlApi.GetString(reader, o.Name);
            row.IsUnique = DdlApi.GetBoolean(reader, o.Unique);
            row.Ordinal = DdlApi.GetInt32(reader, o.Ordinal);
            row.Column = DdlApi.GetString(reader, o.Column);
            row.Descending = DdlApi.GetBoolean(reader, o.Descending);
            row.Filter = DdlApi.GetString(reader, o.Filter);
            row.Expression = DdlApi.GetString(reader, o.Expression);
            row.PrefixLength = DdlApi.GetNullableInt32(reader, o.PrefixLength);
            return row;
        }

        private static List<TableIndexDefinition> BuildIndexes(List<RawIndexRow> rows)
        {
            Dictionary<string, List<RawIndexRow>> byName =
                new Dictionary<string, List<RawIndexRow>>(StringComparer.OrdinalIgnoreCase);
            List<string> order = new List<string>();

            for (int i = 0; i < rows.Count; i++)
            {
                RawIndexRow row = rows[i];
                if (string.IsNullOrEmpty(row.Name))
                {
                    continue;
                }

                List<RawIndexRow> group;
                if (!byName.TryGetValue(row.Name, out group))
                {
                    group = new List<RawIndexRow>();
                    byName.Add(row.Name, group);
                    order.Add(row.Name);
                }

                group.Add(row);
            }

            List<TableIndexDefinition> result = new List<TableIndexDefinition>(order.Count);
            for (int i = 0; i < order.Count; i++)
            {
                string name = order[i];
                List<RawIndexRow> group = byName[name];
                group.Sort(CompareIndexColumns);

                List<TableIndexColumnDefinition> columns =
                    new List<TableIndexColumnDefinition>(group.Count);
                for (int j = 0; j < group.Count; j++)
                {
                    string columnName = group[j].Column;
                    string expression = group[j].Expression;

                    // Oracle 的 DESC 索引 / 函数索引列在 ALL_IND_EXPRESSIONS 里分别给 "列名" / 函数式；
                    // 单纯一个带引号标识符的「表达式」还原成列键（D390，真库探针：DESC 索引给 "qty"）。
                    string unquoted;
                    if (expression != null && TryUnquoteSingleIdentifier(expression, out unquoted))
                    {
                        columnName = unquoted;
                        expression = null;
                    }

                    columns.Add(new TableIndexColumnDefinition(
                        columnName, group[j].Ordinal, group[j].Descending,
                        expression, group[j].PrefixLength));
                }

                result.Add(new TableIndexDefinition(
                    name, group[0].IsUnique, columns, group[0].Filter));
            }

            return result;
        }

        private static bool TryUnquoteSingleIdentifier(string expression, out string name)
        {
            name = null;
            string trimmed = expression.Trim();
            if (trimmed.Length < 3)
            {
                return false;
            }

            char quote = trimmed[0];
            if ((quote != '"' && quote != '`') || trimmed[trimmed.Length - 1] != quote)
            {
                return false;
            }

            string inner = trimmed.Substring(1, trimmed.Length - 2);
            if (inner.Length == 0 || inner.IndexOf(quote) >= 0)
            {
                return false;
            }

            name = inner;
            return true;
        }

        private static int CompareIndexColumns(RawIndexRow left, RawIndexRow right)
        {
            return left.Ordinal.CompareTo(right.Ordinal);
        }

        // ───────────────────────── 比对 ─────────────────────────

        private SchemaComparison BuildComparison(
            DdlTable desired,
            TableDefinition actual,
            List<TableIndexDefinition> actualIndexes,
            SchemaCompareOptions options)
        {
            if (options == null)
            {
                options = new SchemaCompareOptions();
            }

            IDdlColumnTypeDialect types = _context.Dialect as IDdlColumnTypeDialect;
            bool typeComparisonAvailable = types != null;

            List<SchemaColumnDifference> columnDifferences =
                BuildColumnDifferences(desired, actual, types, options);

            List<string> expectedPrimaryKey = CollectExpectedPrimaryKey(desired);
            List<string> actualPrimaryKey = new List<string>(actual.PrimaryKey);
            bool primaryKeyMatches = SameNames(expectedPrimaryKey, actualPrimaryKey);

            bool indexesCompared = options.Indexes != null;
            List<SchemaIndexDifference> indexDifferences = indexesCompared
                ? BuildIndexDifferences(options, actualIndexes)
                : new List<SchemaIndexDifference>();

            return new SchemaComparison(
                actual.FullName,
                columnDifferences,
                primaryKeyMatches,
                expectedPrimaryKey,
                actualPrimaryKey,
                indexesCompared,
                indexDifferences,
                actualIndexes,
                typeComparisonAvailable);
        }

        private static List<SchemaColumnDifference> BuildColumnDifferences(
            DdlTable desired,
            TableDefinition actual,
            IDdlColumnTypeDialect types,
            SchemaCompareOptions options)
        {
            List<SchemaColumnDifference> differences = new List<SchemaColumnDifference>();
            HashSet<string> matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < desired.Columns.Count; i++)
            {
                DdlColumn expected = desired.Columns[i];
                TableColumnDefinition actualColumn = actual.FindColumn(expected.Name);
                if (actualColumn == null)
                {
                    differences.Add(new SchemaColumnDifference(
                        expected.Name,
                        SchemaDifferenceKind.Missing,
                        DescribeExpected(expected, types),
                        null,
                        new List<string>()));
                    continue;
                }

                matched.Add(actualColumn.Name);
                List<string> details = new List<string>();

                bool expectedNullable = IsEffectivelyNullable(expected);
                if (expectedNullable != actualColumn.IsNullable)
                {
                    details.Add("可空性: 期望 " + (expectedNullable ? "可空" : "NOT NULL")
                        + "，实际 " + (actualColumn.IsNullable ? "可空" : "NOT NULL"));
                }

                if (expected.IsIdentity != actualColumn.IsIdentity)
                {
                    details.Add("自增: 期望 " + (expected.IsIdentity ? "是" : "否")
                        + "，实际 " + (actualColumn.IsIdentity ? "是" : "否"));
                }

                if (expected.IsUnique != actualColumn.IsUnique)
                {
                    details.Add("单列唯一: 期望 " + (expected.IsUnique ? "是" : "否")
                        + "，实际 " + (actualColumn.IsUnique ? "是" : "否"));
                }

                if (options.CompareTypes && types != null
                    && !types.ColumnTypeMatches(expected, actualColumn))
                {
                    details.Add("类型: 期望 " + types.RenderColumnType(expected)
                        + "，实际 " + ActualTypeText(actualColumn));
                }

                if (details.Count > 0)
                {
                    differences.Add(new SchemaColumnDifference(
                        expected.Name,
                        SchemaDifferenceKind.Different,
                        DescribeExpected(expected, types),
                        DescribeActual(actualColumn),
                        details));
                }
            }

            if (!options.IgnoreExtraColumns)
            {
                for (int i = 0; i < actual.Columns.Count; i++)
                {
                    TableColumnDefinition actualColumn = actual.Columns[i];
                    if (matched.Contains(actualColumn.Name))
                    {
                        continue;
                    }

                    differences.Add(new SchemaColumnDifference(
                        actualColumn.Name,
                        SchemaDifferenceKind.Extra,
                        null,
                        DescribeActual(actualColumn),
                        new List<string>()));
                }
            }

            return differences;
        }

        private static List<string> CollectExpectedPrimaryKey(DdlTable desired)
        {
            List<string> keys = new List<string>();
            for (int i = 0; i < desired.Columns.Count; i++)
            {
                if (desired.Columns[i].IsPrimary)
                {
                    keys.Add(desired.Columns[i].Name);
                }
            }

            return keys;
        }

        private static List<SchemaIndexDifference> BuildIndexDifferences(
            SchemaCompareOptions options, List<TableIndexDefinition> actualIndexes)
        {
            ValidateDesiredIndexes(options.Indexes);

            Dictionary<string, TableIndexDefinition> actualByName =
                new Dictionary<string, TableIndexDefinition>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < actualIndexes.Count; i++)
            {
                actualByName[actualIndexes[i].Name] = actualIndexes[i];
            }

            HashSet<string> matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<SchemaIndexDifference> differences = new List<SchemaIndexDifference>();

            for (int i = 0; i < options.Indexes.Count; i++)
            {
                DdlIndex expected = options.Indexes[i];
                TableIndexDefinition actualIndex;
                if (!actualByName.TryGetValue(expected.Name, out actualIndex))
                {
                    differences.Add(new SchemaIndexDifference(
                        expected.Name,
                        SchemaDifferenceKind.Missing,
                        new List<string>()));
                    continue;
                }

                matched.Add(actualIndex.Name);
                List<string> details = new List<string>();

                if (expected.IsUnique != actualIndex.IsUnique)
                {
                    details.Add("唯一: 期望 " + (expected.IsUnique ? "是" : "否")
                        + "，实际 " + (actualIndex.IsUnique ? "是" : "否"));
                }

                if (!SameIndexColumns(expected.Columns, actualIndex.Columns))
                {
                    details.Add("列: 期望 " + JoinDesiredIndexColumns(expected.Columns)
                        + "，实际 " + JoinIndexColumns(actualIndex.Columns));
                }

                if (details.Count > 0)
                {
                    differences.Add(new SchemaIndexDifference(
                        expected.Name,
                        SchemaDifferenceKind.Different,
                        details));
                }
            }

            if (!options.IgnoreExtraIndexes)
            {
                for (int i = 0; i < actualIndexes.Count; i++)
                {
                    TableIndexDefinition actualIndex = actualIndexes[i];
                    if (!matched.Contains(actualIndex.Name))
                    {
                        differences.Add(new SchemaIndexDifference(
                            actualIndex.Name,
                            SchemaDifferenceKind.Extra,
                            new List<string>()));
                    }
                }
            }

            return differences;
        }

        private static void ValidateDesiredIndexes(IList<DdlIndex> indexes)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < indexes.Count; i++)
            {
                DdlIndex index = indexes[i];
                if (index == null)
                {
                    throw new ArgumentException("期望索引不能为 null。", "options");
                }

                if (string.IsNullOrEmpty(index.Name))
                {
                    throw new ArgumentException("期望索引必须有名字。", "options");
                }

                if (!names.Add(index.Name))
                {
                    throw new ArgumentException(
                        "期望索引名重复: \"" + index.Name + "\"。", "options");
                }

                if (index.Columns == null || index.Columns.Count == 0)
                {
                    throw new ArgumentException(
                        "期望索引 \"" + index.Name + "\" 至少要有一列。", "options");
                }

                for (int j = 0; j < index.Columns.Count; j++)
                {
                    // 委托 DdlDefinitionGuard（D381）：期望侧与渲染侧必须同一份判据。
                    // 这里原先自己写「列名不能为空」，加了表达式键之后，
                    // db.Ddl.CreateIndex 能建、CompareEntity 却直接拒 —— 同一个定义两个出口两种行为。
                    DdlDefinitionGuard.ValidateIndexColumn(index.Columns[j], index.Name, j);
                }
            }
        }

        /// <summary>
        /// 逐位比对索引键：列名 / 表达式 + 方向 + 前缀长度（D368，D390 扩表达式 / 前缀）。
        /// <para>
        /// <b>方向必须比</b>：只比列名的话，「期望 <c>(a DESC)</c>、实际 <c>(a ASC)</c>」会判成
        /// <c>IsSame == true</c>，而这个差异恰恰决定 <c>ORDER BY a DESC</c> 能不能走进索引。
        /// 读侧 <see cref="TableIndexColumnDefinition.Descending"/> 早就读得到。
        /// </para>
        /// <para>
        /// <b>表达式键（D390）</b>：期望给 <see cref="DdlIndexColumn.Expression"/>，实际读侧给
        /// <see cref="TableIndexColumnDefinition.Expression"/>；两边都按 <see cref="NormalizeExpression"/>
        /// 归一后比较（去空白 / 标识符引号 / 大小写 / 外层括号、去掉 PostgreSQL 自动补的
        /// <c>::type</c> 标注 —— 例如目录的 <c>lower(name::text)</c> 与用户写的 <c>lower(name)</c> 判等）。
        /// <b>SQLite 的表达式键读不回原文</b>（实际 <c>Expression == null</c>）⇒ 一律判不同，不假装相等。
        /// </para>
        /// <para>
        /// <b>前缀长度（D390）</b>：<see cref="DdlIndexColumn.PrefixLength"/> 与
        /// <see cref="TableIndexColumnDefinition.PrefixLength"/> 逐位相等（MySQL 的 <c>col(10)</c>）。
        /// </para>
        /// </summary>
        private static bool SameIndexColumns(
            IList<DdlIndexColumn> expected, IReadOnlyList<TableIndexColumnDefinition> actual)
        {
            if (expected.Count != actual.Count)
            {
                return false;
            }

            for (int i = 0; i < expected.Count; i++)
            {
                DdlIndexColumn left = expected[i];
                TableIndexColumnDefinition right = actual[i];
                if (left == null || left.Descending != right.Descending)
                {
                    return false;
                }

                bool leftExpression = left.Expression != null;
                bool rightExpression = right.Name == null;
                if (leftExpression != rightExpression)
                {
                    return false;
                }

                if (leftExpression)
                {
                    if (right.Expression == null
                        || !string.Equals(
                            NormalizeExpression(left.Expression),
                            NormalizeExpression(right.Expression),
                            StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
                else
                {
                    if (!string.Equals(left.Name, right.Name, StringComparison.OrdinalIgnoreCase)
                        || left.PrefixLength != right.PrefixLength)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// 表达式比对用的归一化（D390）：字符串字面量原样保留（含大小写与引号内容）；
        /// 字面量外忽略空白、去掉标识符引号（<c>"</c> / <c>`</c> / <c>[ ]</c>）、
        /// 统一小写、去掉 PostgreSQL 自动补的 <c>::type</c> 转换标注，并去掉最外层冗余括号。
        /// <para>
        /// 是<b>比对用的近似</b>，不改变目录原文（读侧仍保留原文）。不归一字符串字面量内的字符，
        /// 避免把 <c>'A'</c> 与 <c>'a'</c> 判等。
        /// </para>
        /// </summary>
        private static string NormalizeExpression(string expression)
        {
            if (string.IsNullOrEmpty(expression))
            {
                return string.Empty;
            }

            StringBuilder sb = new StringBuilder(expression.Length);
            bool inString = false;
            int i = 0;
            while (i < expression.Length)
            {
                char c = expression[i];
                if (inString)
                {
                    sb.Append(c);
                    if (c == '\'')
                    {
                        if (i + 1 < expression.Length && expression[i + 1] == '\'')
                        {
                            sb.Append('\'');
                            i += 2;
                            continue;
                        }

                        inString = false;
                    }

                    i++;
                    continue;
                }

                if (c == '\'')
                {
                    inString = true;
                    sb.Append(c);
                    i++;
                    continue;
                }

                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }

                if (c == '"' || c == '`' || c == '[' || c == ']')
                {
                    i++;
                    continue;
                }

                if (c == ':' && i + 1 < expression.Length && expression[i + 1] == ':')
                {
                    i += 2;
                    while (i < expression.Length)
                    {
                        char t = expression[i];
                        if (char.IsLetterOrDigit(t) || t == '_' || t == '.' || t == '[' || t == ']')
                        {
                            i++;
                            continue;
                        }

                        break;
                    }

                    continue;
                }

                sb.Append(char.ToLowerInvariant(c));
                i++;
            }

            string text = sb.ToString();
            while (text.Length >= 2 && text[0] == '(' && text[text.Length - 1] == ')'
                && IsWrappedByOuterParens(text))
            {
                text = text.Substring(1, text.Length - 2);
            }

            return text;
        }

        private static bool IsWrappedByOuterParens(string text)
        {
            int depth = 0;
            bool inString = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (c == '\'')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '\'')
                        {
                            i++;
                            continue;
                        }

                        inString = false;
                    }

                    continue;
                }

                if (c == '\'')
                {
                    inString = true;
                    continue;
                }

                if (c == '(')
                {
                    depth++;
                }
                else if (c == ')')
                {
                    depth--;
                    if (depth == 0 && i < text.Length - 1)
                    {
                        return false;
                    }
                }
            }

            return depth == 0;
        }

        private static bool SameNames(IReadOnlyList<string> left, IReadOnlyList<string> right)
        {
            if (left.Count != right.Count)
            {
                return false;
            }

            for (int i = 0; i < left.Count; i++)
            {
                if (!string.Equals(left[i], right[i], StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        // ───────────────────────── 描述文本 ─────────────────────────

        private static bool IsEffectivelyNullable(DdlColumn column)
        {
            return column.IsNullable && !column.IsPrimary && !column.IsIdentity;
        }

        private static string DescribeExpected(DdlColumn column, IDdlColumnTypeDialect types)
        {
            string type = types != null
                ? types.RenderColumnType(column)
                : FallbackTypeText(column);

            return type + (IsEffectivelyNullable(column) ? " NULL" : " NOT NULL")
                + (column.IsIdentity ? " IDENTITY" : string.Empty);
        }

        private static string DescribeActual(TableColumnDefinition column)
        {
            return ActualTypeText(column)
                + (column.IsNullable ? " NULL" : " NOT NULL")
                + (column.IsIdentity ? " IDENTITY" : string.Empty);
        }

        private static string ActualTypeText(TableColumnDefinition column)
        {
            if (!string.IsNullOrEmpty(column.DataType))
            {
                return column.DataType;
            }

            return string.IsNullOrEmpty(column.TypeName) ? "(未声明类型)" : column.TypeName;
        }

        private static string FallbackTypeText(DdlColumn column)
        {
            if (!string.IsNullOrEmpty(column.DbType))
            {
                return column.DbType;
            }

            return column.ClrType == null ? "(未声明类型)" : column.ClrType.Name;
        }

        /// <summary>
        /// 把<b>期望侧</b>（<see cref="DdlIndexColumn"/>）拼成「列名 ASC / DESC」串。
        /// <para>
        /// 与 <see cref="JoinIndexColumns"/> 同口径（都用 <c>ToString()</c> 的「名字 + 方向」形态）。
        /// 否则差异报文里「期望 a」对「实际 a ASC」，看起来像差异其实不是。
        /// </para>
        /// </summary>
        private static string JoinDesiredIndexColumns(IList<DdlIndexColumn> columns)
        {
            if (columns == null || columns.Count == 0)
            {
                return "无";
            }

            string[] texts = new string[columns.Count];
            for (int i = 0; i < columns.Count; i++)
            {
                texts[i] = columns[i] == null ? "(null)" : columns[i].ToString();
            }

            return string.Join(", ", texts);
        }

        private static string JoinIndexColumns(IReadOnlyList<TableIndexColumnDefinition> columns)
        {
            if (columns.Count == 0)
            {
                return "无";
            }

            string[] names = new string[columns.Count];
            for (int i = 0; i < columns.Count; i++)
            {
                names[i] = columns[i].ToString();
            }

            return string.Join(", ", names);
        }

        private static string[] ToArray(IList<string> source)
        {
            string[] array = new string[source.Count];
            for (int i = 0; i < source.Count; i++)
            {
                array[i] = source[i];
            }

            return array;
        }

        // ───────────────────────── 查找 / 辅助 ─────────────────────────

        private TableDefinition GetRequiredTable(string table, string schema)
        {
            if (string.IsNullOrEmpty(table))
            {
                throw new ArgumentException("表名不能为空。", "table");
            }

            _context.ThrowIfDisposed();
            return _context.Ddl.GetTable(table, schema);
        }

        private async Task<TableDefinition> GetRequiredTableAsync(
            string table, string schema, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(table))
            {
                throw new ArgumentException("表名不能为空。", "table");
            }

            _context.ThrowIfDisposed();
            return await _context.Ddl.GetTableAsync(table, schema, cancellationToken)
                .ConfigureAwait(false);
        }

        private static TableColumnDefinition RequireColumn(TableDefinition table, string column)
        {
            TableColumnDefinition found = table.FindColumn(column);
            if (found == null)
            {
                throw new InvalidOperationException(
                    "索引 \"" + column + "\" 在表 \"" + table.FullName + "\" 上不存在。");
            }

            return found;
        }

        private static TableIndexDefinition RequireIndex(
            IList<TableIndexDefinition> indexes, string index)
        {
            TableIndexDefinition found = FindIndex(indexes, index);
            if (found == null)
            {
                throw new InvalidOperationException("索引 \"" + index + "\" 不存在。");
            }

            return found;
        }

        private static TableIndexDefinition FindIndex(
            IList<TableIndexDefinition> indexes, string name)
        {
            for (int i = 0; i < indexes.Count; i++)
            {
                if (string.Equals(indexes[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return indexes[i];
                }
            }

            return null;
        }

        private static List<string> CollectIdentityColumns(TableDefinition table)
        {
            List<string> columns = new List<string>();
            for (int i = 0; i < table.Columns.Count; i++)
            {
                if (table.Columns[i].IsIdentity)
                {
                    columns.Add(table.Columns[i].Name);
                }
            }

            return columns;
        }

        private sealed class RawIndexRow
        {
            public string Name;
            public bool IsUnique;
            public int Ordinal;
            public string Column;
            public bool Descending;
            public string Filter;
            public string Expression;
            public int? PrefixLength;
        }
    }
}


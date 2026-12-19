using System;
using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>带临时表能力的测试方言</b>（P37）—— 为「Dispose 吞异常」这条分支造<b>确定性失败</b>。
    /// <para>
    /// 为什么不直接在 <see cref="TestDialect"/> 上加：那会让所有既有 Core 用例凭空多出临时表能力
    /// （例如「方言不支持 L3 ⇒ 抛」这类断言的前提会变）。派生一个只有本组用例用的方言，风险面最小。
    /// </para>
    /// <para>
    /// 为什么不走真库：五家里 SS / PG / SQLite 的 DROP 都是 <c>IF EXISTS</c>（删不存在的表会
    /// <b>成功</b>），Oracle 的 <c>ORA-14452</c> 又需要专门夹具 —— 想稳定复现「DROP 失败」，
    /// 只有 <c>FakeConnection.ExecuteThrows</c> 一条路。
    /// </para>
    /// </summary>
    internal class TempTableTestDialect : TestDialect, ITempTableDialect
    {
        /// <summary>CREATE 走的是「普通的建表语句」，不隐式提交（与 SS / PG 一致）。</summary>
        bool ITempTableDialect.TempTableDdlImplicitCommit
        {
            get { return false; }
        }

        /// <summary>本替身不模拟 <c>SET IDENTITY_INSERT</c>。</summary>
        bool ITempTableDialect.NeedsIdentityInsertWrap
        {
            get { return false; }
        }

        /// <summary>名字原样返回（不做 <c>#</c> 前缀 / 大写化）。</summary>
        string ITempTableDialect.MapTempTableName(string logicalName)
        {
            return logicalName;
        }

        /// <summary>不给 schema —— 与 PG / SQLite 一致。</summary>
        string ITempTableDialect.MapTempTableSchema(string entitySchema)
        {
            return null;
        }

        string ITempTableDialect.FormatTempTableRef(string mappedName, string schema)
        {
            return "\"" + mappedName + "\"";
        }

        /// <summary>只求「能执行」，DDL 文本不参与断言。</summary>
        string ITempTableDialect.RenderCreateTempTable(
            string mappedName, string schema, IReadOnlyList<ColumnInfo> columns,
            IList<IList<ColumnInfo>> uniqueConstraints)
        {
            return "CREATE TEMP TABLE \"" + mappedName + "\"";
        }

        string ITempTableDialect.RenderCreateTempIndex(
            string mappedName, string schema, string indexName, IReadOnlyList<ColumnInfo> columns)
        {
            return "CREATE INDEX \"" + indexName + "\" ON \"" + mappedName + "\"";
        }

        /// <summary>
        /// 故意<b>不</b>带 <c>IF EXISTS</c>：本替身的唯一用途是让 DROP 能失败
        /// （失败由 <see cref="FakeConnection.ExecuteThrows"/> 注入，而不是靠名字不存在）。
        /// </summary>
        string ITempTableDialect.RenderDropTempTable(string mappedName, string schema)
        {
            return "DROP TABLE \"" + mappedName + "\"";
        }

        /// <summary>
        /// 存在性探测的返回值（默认 <c>true</c>：本替身原先不做探测，表"一直存在"）。
        /// <para>
        /// 置为 <c>false</c> 用来模拟「DROP 失败，但表其实已经不在了」——
        /// 连接瞬断时命令可能已在服务端执行完、只有响应丢了（P44）。清理路径据此判定"已删"。
        /// </para>
        /// </summary>
        internal bool ExistsResult = true;

        /// <summary>
        /// 置 <c>true</c> 让存在性探测<b>直接抛</b>（模拟"连接已断，连表还在不在都不知道"）。
        /// </summary>
        internal bool ExistenceProbeThrows;

        /// <summary>存在性探测（返回值受 <see cref="ExistsResult"/> 控制）。</summary>
        bool ITempTableDialect.TempTableExists(DbConnection connection, string mappedName, string schema)
        {
            if (ExistenceProbeThrows)
            {
                throw new InvalidOperationException("模拟存在性探测失败（连接已断）");
            }

            return ExistsResult;
        }
    }
}

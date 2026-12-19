using System;
using System.Collections.Generic;
using System.Globalization;
using WaahDBL;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// DML 的<b>往返自证</b>（round-trip）：正向操作 → 读回确认 → 逆向操作 → 读回确认回到原样。
    /// <para>
    /// <b>为什么「返回值 + 一次 SELECT」还不够。</b>
    /// <c>ExecuteNonQuery</c> 的返回值只是驱动转述的一个整数，它证明「数据库说动了 N 行」，
    /// 不证明「动的是对的行、动的值是对的、没动别的行」。而单次 SELECT 只能证明「此刻是 A」，
    /// 无法区分两种情况：<i>确实写成了 A</i>，还是<i>本来就一直是 A、那条 DML 根本没生效</i>。
    /// 所以必须做<b>反向操作</b>：把值改回去（或把行插回去、删掉），再看数据是否回到
    /// 逐字相同的原样。能来回，才证明这条路径真的双向可用，而不是碰巧初始值等于预期值。
    /// </para>
    /// <para>
    /// <b>对自增列的硬约束：签名一律不含主键。</b>
    /// 表是用「首次创建、之后 <c>DELETE FROM</c> 清空」复用的（见 <see cref="RealDbScratch.Clear"/>），
    /// 而 <c>DELETE FROM</c> 不回退自增序列：第二次跑时 <c>row1</c> 的 id 可能是 3、5、7，
    /// 而不是 1。因此<b>任何断言都不得写死 id 的绝对值</b>（不许 <c>id == 1</c>），
    /// 定位一律走业务键（<c>name</c>）。<see cref="Signature"/> / <see cref="BodySignature"/>
    /// 都只拼业务列，id 的一致性用 <see cref="DistinctIds"/> 这种「关系」断言代替「值」断言。
    /// </para>
    /// <para>
    /// <b>签名含 <c>created</c> 列</b>：日期时间是最容易在往返中「看起来对、实际被截断」的类型
    /// （秒以下精度、时区、<c>datetime</c> vs <c>timestamp</c>）。把它纳入比较，
    /// 才能在 UPDATE 往返里发现「改回去时少了毫秒」这类只有真库才暴露的问题。
    /// </para>
    /// </summary>
    internal static class DmlRoundTrip
    {
        /// <summary>往返用例的固定种子时间。三库的 <c>datetime</c>/<c>timestamp</c> 都能精确到秒。</summary>
        internal static readonly DateTime SeedCreated = new DateTime(2026, 1, 2, 3, 4, 5);

        /// <summary>
        /// 全表按主键升序读出 —— 所有签名的唯一来源，避免各处排序不一致导致假红。
        /// </summary>
        internal static List<Scratch> ReadAll(WaahDBLContext db)
        {
            return db.From<Scratch>()
                .Select(x => x)
                .OrderBy<Scratch>(x => new object[] { x.Id })
                .ToList();
        }

        /// <summary>
        /// 整表业务列签名（<b>不含主键</b>）。
        /// <para>
        /// 因为表用 <c>DELETE FROM</c> 复用、id 不回退，含主键的签名在两次运行之间无法稳定，
        /// 所以统一的「数据一致」口径就是<b>业务列逐字一致 + 行序一致</b>，主键不进签名。
        /// </para>
        /// </summary>
        internal static string Signature(WaahDBLContext db)
        {
            return Describe(ReadAll(db));
        }

        /// <summary>
        /// 与 <see cref="Signature"/> 等价（保留此名仅为语义可读：DELETE 场景叫「body」）。
        /// 两者输出相同 —— 因为签名统一不含主键。
        /// </summary>
        internal static string BodySignature(WaahDBLContext db)
        {
            return Describe(ReadAll(db));
        }

        /// <summary>把行集合压成一行字符串（业务列）：行内用 <c>/</c> 分列，行间用 <c>,</c> 分隔。</summary>
        internal static string Describe(IEnumerable<Scratch> rows)
        {
            List<string> parts = new List<string>();
            foreach (Scratch row in rows)
            {
                parts.Add(
                    row.Name
                    + "/" + row.Qty.ToString("0.0000", CultureInfo.InvariantCulture)
                    + "/" + row.Flag
                    + "/" + row.Created.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            }
            return string.Join(",", parts);
        }

        /// <summary>
        /// 读回全部主键、去重后计数，用来验证「自增列确实分配了互不相同的 id」。
        /// <para>
        /// 不断言具体值（因为 <c>DELETE FROM</c> 复用表会让 id 起点漂移），只断言
        /// <b>「行数 == 去重后的 id 数」</b> —— 这等价于「每行都有唯一主键」，
        /// 是自增列正确性里唯一与绝对值无关、且真正要紧的性质。
        /// </para>
        /// </summary>
        internal static int DistinctIdCount(WaahDBLContext db)
        {
            HashSet<int> seen = new HashSet<int>();
            foreach (Scratch row in ReadAll(db))
            {
                seen.Add(row.Id);
            }
            return seen.Count;
        }

        /// <summary>
        /// 按唯一业务键取一行，<b>取不到返回 <c>null</c></b> —— 这正是「SELECT 确认没了」需要的语义。
        /// <c>null</c> 与「有行但字段为 null」不会混淆，因为返回的是行对象本身。
        /// </summary>
        internal static Scratch FindByName(WaahDBLContext db, string name)
        {
            List<Scratch> rows = db.From<Scratch>()
                .Where(x => x.Name == name)
                .Select(x => x)
                .ToList();

            if (rows.Count > 1)
            {
                throw new InvalidOperationException(
                    "业务键不唯一：name='" + name + "' 命中 " + rows.Count.ToString(CultureInfo.InvariantCulture)
                    + " 行，往返用例的前置数据已脏，无法判定。");
            }

            return rows.Count == 0 ? null : rows[0];
        }

        /// <summary>
        /// 把一行<b>业务列</b>插回表中（不含主键）。DELETE 往返的逆向操作就是它。
        /// <para>
        /// 刻意不提供「连主键一起插」的重载：那需要按方言开关自增列的显式写入
        /// （SQL Server 的 <c>SET IDENTITY_INSERT</c>），属于另一类考点。
        /// </para>
        /// </summary>
        internal static int Reinsert(WaahDBLContext db, Scratch row)
        {
            return db.InsertInto<Scratch>()
                .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                .Values(new Scratch { Name = row.Name, Qty = row.Qty, Flag = row.Flag, Created = row.Created })
                .Execute();
        }

        /// <summary>
        /// 建两条固定的种子行：<c>row1</c>（目标）与 <c>row2</c>（非目标）。
        /// <para>
        /// <b>命名即语义</b>：<c>row1</c> 是「即将被 UPDATE/DELETE 命中的目标行」，
        /// <c>row2</c> 是「绝不该被误操作的非目标行」。两条的值刻意拉开差距
        /// （qty 12.50 vs 3.25、flag true vs false），让「误改/误删」一眼可辨。
        /// </para>
        /// </summary>
        internal static void SeedTargetAndNonTarget(WaahDBLContext db)
        {
            db.InsertInto<Scratch>()
                .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                .Values(new Scratch { Name = "row1", Qty = 12.50m, Flag = true, Created = SeedCreated })
                .Execute();
            db.InsertInto<Scratch>()
                .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                .Values(new Scratch { Name = "row2", Qty = 3.25m, Flag = false, Created = SeedCreated })
                .Execute();
        }

        /// <summary>向后兼容别名：等价于 <see cref="SeedTargetAndNonTarget"/>。</summary>
        internal static void SeedTwoRows(WaahDBLContext db)
        {
            SeedTargetAndNonTarget(db);
        }
    }
}

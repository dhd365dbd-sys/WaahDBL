using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// <b><c>ExecuteBulk</c> 灌临时表时，自增列的值必须保留</b>（D283）。
    /// <para>
    /// <b>这是真 bug，而且是静默的</b>：<c>SqlBulkCopy</c> 的 <c>KeepIdentity</c> 默认 <c>false</c>，
    /// 于是源数据里的 <c>Id</c> 被<b>直接丢弃</b>、由数据库重新生成 —— 数据能写进去、不报任何错，
    /// 但每一行的主键都变了。临时表灌数的典型用途恰恰是「把一批带 Id 的数据搬进来」
    /// （例如做批量更新前的 staging），Id 一换整批数据就对不上。
    /// </para>
    /// <para>
    /// 修复：<c>SqlBulkCopy</c> 构造时加 <c>SqlBulkCopyOptions.KeepIdentity</c>。
    /// 源数据没有该列时这个选项不生效，所以对普通表灌数无影响。
    /// </para>
    /// <para>
    /// 只有 SQL Server 有这条通道（其余方言的 bulk 走多行 VALUES，Identity 由多行 VALUES 的
    /// <c>SET IDENTITY_INSERT</c> 包裹处理）。
    /// </para>
    /// </summary>
    public class TempTableBulkIdentityTests
    {
        [RealDbFact(DbEngine.SqlServer)]
        public void 临时表批量灌数_保留自增Id()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                TempTable<Scratch> t = db.TempTable<Scratch>().Create();
                try
                {
                    db.InsertInto<Scratch>(t.Slot)
                        .Columns(x => new { x.Id, x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new List<Scratch>
                        {
                            new Scratch { Id = 101, Name = "a", Qty = 1m, Flag = true, Created = new DateTime(2026, 1, 1) },
                            new Scratch { Id = 202, Name = "b", Qty = 2m, Flag = false, Created = new DateTime(2026, 1, 2) },
                        })
                        .ExecuteBulk(new BulkConfig());

                    List<int> ids = db.From<Scratch>(t.Slot).Select(x => x.Id).ToList().OrderBy(x => x).ToList();

                    // ★ 修复前这里是 [1, 2] —— 库重新生成的序号，源 Id 被静默丢弃。
                    Assert.Equal(new[] { 101, 202 }, ids.ToArray());
                }
                finally
                {
                    t.Dispose();
                }
            }
        }
    }
}

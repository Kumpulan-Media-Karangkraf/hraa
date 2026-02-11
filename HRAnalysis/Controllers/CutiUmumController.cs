using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HRAnalysis.Models;
using HRAnalysis.Data;
using Microsoft.EntityFrameworkCore.Storage;

namespace HRAnalysis.Controllers
{
    public class CutiUmumController : Controller
    {
        private readonly AppDbContext _context;

        public CutiUmumController(AppDbContext context)
        {
            _context = context;
        }

        [HttpPost]
        public async Task<IActionResult> CheckStaffMatch(string idStaff)
        {
            if (string.IsNullOrWhiteSpace(idStaff))
            {
                TempData["Message"] = "Please provide a Staff ID.";
                return RedirectToAction("Index");
            }

            var trimmedIdStaff = idStaff.Trim();

            // Retrieve kesalahan records for the staff (async, no Trim/ToLower on entity)
            var kesalahanList = await _context.tbl_ATTKesalahan
                .Where(k => k.IdStaff == trimmedIdStaff)
                .ToListAsync();

            // Retrieve tugasan records for the staff (async, no Trim/ToLower on entity)
            var tugasanList = await _context.v_HRA_ATTSemakan_BorangTugasan
                .Where(t => t.NoPekerja == trimmedIdStaff)
                .ToListAsync();

            // Pre-fetch ALL existing semakan records for this staff into a dictionary
            // keyed by (IdStaff, Trk.Date) to avoid N+1 queries inside the nested loop
            var existingSemakanList = await _context.tbl_ATTSemakanV1
                .Where(s => s.IdStaff == trimmedIdStaff)
                .ToListAsync();

            var existingSemakanDict = existingSemakanList
                .GroupBy(s => new { s.IdStaff, TrkDate = s.Trk.Date })
                .ToDictionary(
                    g => g.Key,
                    g => g.First()
                );

            bool isFound = false;

            foreach (var kesalahan in kesalahanList)
            {
                foreach (var tugasan in tugasanList)
                {
                    if (kesalahan.Trk.Date >= tugasan.TarikhMula.Date && kesalahan.Trk.Date <= tugasan.TarikhTamat.Date)
                    {
                        isFound = true;

                        // Look up from pre-fetched dictionary instead of querying DB
                        var lookupKey = new { IdStaff = trimmedIdStaff, TrkDate = tugasan.TarikhMula.Date };
                        existingSemakanDict.TryGetValue(lookupKey, out var existingRecord);

                        if (existingRecord != null)
                        {
                            // Update existing record
                            existingRecord.Name = kesalahan.Name;
                            existingRecord.AplikasiName = "Borang Tugasan";
                            existingRecord.IdAplikasi = tugasan.IDTugasan;
                            existingRecord.Catatan = tugasan.Catatan;
                            existingRecord.TarikhMula = tugasan.TarikhMula;
                            existingRecord.TarikhTamat = tugasan.TarikhTamat;
                            existingRecord.BilHari = (float)(tugasan.TarikhTamat - tugasan.TarikhMula).TotalDays + 1;
                            _context.tbl_ATTSemakanV1.Update(existingRecord);
                        }
                        else
                        {
                            // Add new record
                            var newRecord = new tbl_ATTSemakanV1
                            {
                                IdStaff = trimmedIdStaff,
                                Name = kesalahan.Name,
                                Trk = tugasan.TarikhMula,
                                AplikasiName = "Borang Tugasan",
                                IdAplikasi = tugasan.IDTugasan,
                                Catatan = tugasan.Catatan,
                                TarikhMula = tugasan.TarikhMula,
                                TarikhTamat = tugasan.TarikhTamat,
                                BilHari = (float)(tugasan.TarikhTamat - tugasan.TarikhMula).TotalDays + 1
                            };
                            await _context.tbl_ATTSemakanV1.AddAsync(newRecord);

                            // Add to dictionary so subsequent iterations see it
                            existingSemakanDict[lookupKey] = newRecord;
                        }
                    }
                }
            }

            // Batch save: single SaveChangesAsync call after all loops
            if (isFound)
            {
                await _context.SaveChangesAsync();
                TempData["Message"] = "Staff Match Found and Processed!";
            }
            else
            {
                TempData["Message"] = "No Match Found.";
            }

            return RedirectToAction("Index");
        }




        [HttpPost]
        public async Task<IActionResult> ProcessAllSemakanMatches(string activeTab = "kesalahan")
        {
            int insertedCutiCount = 0;
            int insertedBorangACount = 0;
            int updatedCount = 0;

            using (IDbContextTransaction transaction = await _context.Database.BeginTransactionAsync())
            {
                try
                {
                    // === 1. PROCESS CUTI UMUM ===
                    var cutiMatches = from att in _context.v_HRA_AttKesalahan
                                      join cuti in _context.v_HRA_ATTSemakan_CutiUmum
                                      on new { Tarikh = att.Tarikh.Date, att.idstaff }
                                      equals new { Tarikh = cuti.Tarikh.Date, idstaff = cuti.keycode }
                                      select new
                                      {
                                          att.idstaff,
                                          att.Nama,
                                          Trk = att.Tarikh,
                                          Catatan = "Cuti Umum"
                                      };

                    var cutiMatchList = await cutiMatches.ToListAsync();

                    // Pre-fetch existing semakan records for "Cuti Umum" to avoid N+1 AnyAsync calls
                    var cutiStaffIds = cutiMatchList.Select(r => r.idstaff).Distinct().ToList();
                    var existingCutiSemakan = await _context.tbl_ATTSemakan
                        .Where(x => cutiStaffIds.Contains(x.IdStaff) && x.Catatan == "Cuti Umum")
                        .ToListAsync();
                    var existingCutiSet = new HashSet<(string IdStaff, DateTime TrkDate)>(
                        existingCutiSemakan.Select(x => (x.IdStaff, x.Trk.Date))
                    );

                    // Pre-fetch kesalahan records for these staff to avoid N+1 FirstOrDefaultAsync calls
                    var existingKesalahanForCuti = await _context.tbl_ATTKesalahan
                        .Where(k => cutiStaffIds.Contains(k.IdStaff))
                        .ToListAsync();
                    var kesalahanCutiDict = existingKesalahanForCuti
                        .GroupBy(k => new { k.IdStaff, TrkDate = k.Trk.Date })
                        .ToDictionary(g => (g.Key.IdStaff, g.Key.TrkDate), g => g.First());

                    foreach (var record in cutiMatchList)
                    {
                        bool exists = existingCutiSet.Contains((record.idstaff, record.Trk.Date));

                        if (!exists)
                        {
                            var newSemakan = new tbl_ATTSemakan
                            {
                                IdStaff = record.idstaff,
                                Name = record.Nama,
                                Trk = record.Trk,
                                Catatan = record.Catatan
                            };

                            _context.tbl_ATTSemakan.Add(newSemakan);
                            // Must save here to get the DB-generated IdSemakan
                            await _context.SaveChangesAsync();

                            if (kesalahanCutiDict.TryGetValue((record.idstaff, record.Trk.Date), out var existingKesalahan))
                            {
                                existingKesalahan.IdSemakan = newSemakan.IdSemakan;
                                _context.tbl_ATTKesalahan.Update(existingKesalahan);
                                updatedCount++;
                            }

                            existingCutiSet.Add((record.idstaff, record.Trk.Date));
                            insertedCutiCount++;
                        }
                    }

                    // Batch save remaining kesalahan updates for cuti
                    await _context.SaveChangesAsync();

                    // === 2. PROCESS BORANG A ===
                    var borangAMatches = from kesalahan in _context.tbl_ATTKesalahan
                                         join borangA in _context.v_HRA_ATTSemakan_BorangA
                                         on new { IdStaff = kesalahan.IdStaff, Tarikh = kesalahan.Trk.Date }
                                         equals new { IdStaff = borangA.NoPekerja, Tarikh = borangA.Tarikh.Date }
                                         select new
                                         {
                                             KesalahanId = kesalahan.Id,
                                             kesalahan.IdStaff,
                                             kesalahan.Name,
                                             kesalahan.Trk,
                                             kesalahan.IdSemakan,
                                             AplikasiName = borangA.Nama,
                                             IdAplikasi = borangA.IdAplikasi,
                                             borangA.Catatan
                                         };

                    var borangAMatchList = await borangAMatches.ToListAsync();

                    // Pre-fetch existing semakan records to avoid N+1 AnyAsync calls
                    var borangAStaffIds = borangAMatchList.Select(m => m.IdStaff).Distinct().ToList();
                    var existingBorangASemakan = await _context.tbl_ATTSemakan
                        .Where(x => borangAStaffIds.Contains(x.IdStaff) && x.IdAplikasi != null)
                        .ToListAsync();
                    var existingBorangASet = new HashSet<(string IdStaff, DateTime TrkDate, int? IdAplikasi)>(
                        existingBorangASemakan
                            .Where(x => x.IdAplikasi != null)
                            .Select(x => (x.IdStaff, x.Trk.Date, x.IdAplikasi))
                    );

                    // Pre-fetch kesalahan records by Id for updates to avoid N+1 FirstOrDefaultAsync calls
                    var kesalahanIds = borangAMatchList
                        .Where(m => m.IdSemakan == null)
                        .Select(m => m.KesalahanId)
                        .Distinct()
                        .ToList();
                    var kesalahanForBorangA = await _context.tbl_ATTKesalahan
                        .Where(k => kesalahanIds.Contains(k.Id))
                        .ToListAsync();
                    var kesalahanBorangADict = kesalahanForBorangA
                        .ToDictionary(k => k.Id);

                    foreach (var match in borangAMatchList)
                    {
                        bool exists = existingBorangASet.Contains((match.IdStaff, match.Trk.Date, match.IdAplikasi));

                        if (!exists)
                        {
                            var newSemakan = new tbl_ATTSemakan
                            {
                                IdStaff = match.IdStaff,
                                Name = match.Name,
                                Trk = match.Trk,
                                AplikasiName = match.AplikasiName,
                                IdAplikasi = match.IdAplikasi,
                                Catatan = match.Catatan
                            };

                            _context.tbl_ATTSemakan.Add(newSemakan);
                            // Must save here to get the DB-generated IdSemakan
                            await _context.SaveChangesAsync();

                            if (match.IdSemakan == null)
                            {
                                if (kesalahanBorangADict.TryGetValue(match.KesalahanId, out var kesalahanToUpdate))
                                {
                                    kesalahanToUpdate.IdSemakan = newSemakan.IdSemakan;
                                    _context.tbl_ATTKesalahan.Update(kesalahanToUpdate);
                                    updatedCount++;
                                }
                            }

                            existingBorangASet.Add((match.IdStaff, match.Trk.Date, match.IdAplikasi));
                            insertedBorangACount++;
                        }
                    }

                    // Batch save remaining kesalahan updates for Borang A
                    await _context.SaveChangesAsync();

                    await transaction.CommitAsync();
                    TempData["Message"] = $"Cuti Umum: {insertedCutiCount} inserted. Borang A: {insertedBorangACount} inserted. {updatedCount} records updated.";
                    TempData["ActiveTab"] = activeTab; // Store active tab
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    TempData["Error"] = $"Error occurred during combined processing: {ex.Message}";
                    TempData["ActiveTab"] = activeTab; // Store active tab even on error
                }
            }
            return RedirectToAction("Search", "AttKesalahan", new { activeTab = activeTab });

        }
    }
}
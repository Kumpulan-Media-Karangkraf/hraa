using HRAnalysis.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore;
using HRAnalysis.Data;

namespace HRAnalysis.Controllers
{
    public class ProsesSemakanController : Controller
    {
        private readonly AppDbContext _context;

        public ProsesSemakanController(AppDbContext context)
        {
            _context = context;
        }

        [HttpPost]
        public async Task<IActionResult> ProcessAllSemakanMatches(
    string searchIdStaff = "",
     List<string> SelectedUserIds = null,
    string searchNama = "",
    DateTime? dateFrom = null,
    DateTime? dateTo = null,
    string activeTab = "kesalahan",
    int? SelectedRecordId = null)
        {
            int insertedCutiCount = 0;
            int insertedBorangACount = 0;
            int insertedBorangCCount = 0;
            int insertedTugasanCount = 0;
            int updatedCount = 0;
            int insertedCutiSkokrafCount = 0;

            var loggedInUsername = HttpContext.Session.GetString("Username");


            try
            {
                if (SelectedRecordId.HasValue)
                {
                    var recordsToDelete = _context.tbl_ATTSemakanV1
                        .Where(x => x.IdProfile == SelectedRecordId.Value);

                    if (recordsToDelete.Any())
                    {
                        _context.tbl_ATTSemakanV1.RemoveRange(recordsToDelete);
                        await _context.SaveChangesAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                return StatusCode(500, "Error deleting previous semakan records: " + ex.Message);
            }


            using (IDbContextTransaction transaction = await _context.Database.BeginTransactionAsync())
            {
                try
                {
                    // === 1. PROCESS CUTI UMUM (FIXED VERSION) ===

                    //try fetchtbl kesalahan instead of v_hra_attkesalhan

                    var cutiQuery = from att in _context.v_HRA_AttKesalahan
                                    join cuti in _context.v_HRA_ATTSemakan_CutiUmum
                                    on new { Tarikh = att.Tarikh.Date, att.idstaff }
                                    equals new { Tarikh = cuti.Tarikh.Date, idstaff = cuti.keycode }
                                    select new
                                    {
                                        att.idstaff,
                                        att.Nama,
                                        Trk = att.Tarikh,
                                        Catatan = "-"
                                    };

                    // Apply filters
                    if (!string.IsNullOrEmpty(searchIdStaff))
                        cutiQuery = cutiQuery.Where(x => x.idstaff.Contains(searchIdStaff));
                    if (!string.IsNullOrEmpty(searchNama))
                        cutiQuery = cutiQuery.Where(x => x.Nama.Contains(searchNama));
                    if (SelectedUserIds != null && SelectedUserIds.Any())
                    {
                        cutiQuery = cutiQuery.Where(x => SelectedUserIds.Contains(x.idstaff));
                    }
                    if (dateFrom.HasValue)
                        cutiQuery = cutiQuery.Where(x => x.Trk.Date >= dateFrom.Value.Date);
                    if (dateTo.HasValue)
                        cutiQuery = cutiQuery.Where(x => x.Trk.Date <= dateTo.Value.Date);

                    var cutiResults = await cutiQuery.ToListAsync();

                    // Pre-fetch all existing semakan records for Cuti Umum to avoid N+1 queries
                    var cutiStaffIds = cutiResults.Select(r => r.idstaff).Distinct().ToList();
                    var cutiDates = cutiResults.Select(r => r.Trk.Date).Distinct().ToList();

                    var existingSemakanCutiAll = await _context.tbl_ATTSemakanV1
                        .Where(x => cutiStaffIds.Contains(x.IdStaff) &&
                                    x.AplikasiName == "Cuti Umum" &&
                                    x.IdProfile == SelectedRecordId)
                        .ToListAsync();

                    var existingSemakanCutiByUser = existingSemakanCutiAll
                        .Where(x => x.UpdatedBy == loggedInUsername)
                        .ToLookup(x => (x.IdStaff, x.Trk.Date));

                    var existingSemakanCutiByOther = existingSemakanCutiAll
                        .Where(x => x.UpdatedBy != loggedInUsername)
                        .ToLookup(x => (x.IdStaff, x.Trk.Date));

                    // Pre-fetch all v_HRA_AttKesalahan records for lookup
                    var allOriginalKesalahanCuti = await _context.v_HRA_AttKesalahan
                        .Where(v => cutiStaffIds.Contains(v.idstaff))
                        .ToListAsync();
                    var originalKesalahanCutiLookup = allOriginalKesalahanCuti
                        .ToLookup(v => (v.idstaff, v.Tarikh.Date));

                    foreach (var record in cutiResults)
                    {
                        var key = (record.idstaff, record.Trk.Date);
                        var existingSemakan = existingSemakanCutiByUser[key].FirstOrDefault();

                        if (existingSemakan == null)
                        {
                            var newSemakan = new tbl_ATTSemakanV1
                            {
                                IdStaff = record.idstaff,
                                Name = record.Nama,
                                Trk = record.Trk,
                                AplikasiName = "Cuti Umum",
                                Catatan = "Cuti Umum",
                                UpdatedBy = loggedInUsername,
                                IdProfile = SelectedRecordId
                            };
                            _context.tbl_ATTSemakanV1.Add(newSemakan);
                            await _context.SaveChangesAsync();
                            insertedCutiCount++;

                            // Update ALL kesalahan records for this staff and date that don't have IdSemakan yet
                            var kesalahanRecords = await _context.tbl_ATTKesalahan
                                .Where(k => k.IdStaff == record.idstaff &&
                                           k.Trk.Date == record.Trk.Date &&
                                             k.IdProfile == SelectedRecordId &&
                                           k.IdSemakan == null)
                                .ToListAsync();

                            foreach (var kesalahan in kesalahanRecords)
                            {
                                kesalahan.IdProfile = SelectedRecordId;
                                kesalahan.IdSemakan = newSemakan.IdSemakan;
                                kesalahan.Exclude = true;

                                var originalKesalahanRecord = originalKesalahanCutiLookup[(kesalahan.IdStaff, kesalahan.Trk.Date)].FirstOrDefault();
                                if (originalKesalahanRecord != null)
                                {
                                    kesalahan.Syrt = originalKesalahanRecord.Syrt;
                                    kesalahan.Jab = originalKesalahanRecord.Jab;
                                }
                                updatedCount++;
                            }
                            if (kesalahanRecords.Any())
                                _context.tbl_ATTKesalahan.UpdateRange(kesalahanRecords);
                            await _context.SaveChangesAsync();
                        }
                        else
                        {
                            bool needUpdate = false;

                            if (existingSemakan.Name != record.Nama)
                            {
                                existingSemakan.Name = record.Nama;
                                needUpdate = true;
                            }
                            if (existingSemakan.Catatan != record.Catatan)
                            {
                                existingSemakan.Catatan = record.Catatan;
                                needUpdate = true;
                            }

                            if (needUpdate)
                            {
                                _context.tbl_ATTSemakanV1.Update(existingSemakan);
                                updatedCount++;
                            }

                            // Update kesalahan records that don't have this IdSemakan yet
                            var kesalahanRecords = await _context.tbl_ATTKesalahan
                                .Where(k => k.IdStaff == record.idstaff &&
                                           k.Trk.Date == record.Trk.Date &&
                                            k.IdProfile == SelectedRecordId &&
                                           (k.IdSemakan == null || k.IdSemakan != existingSemakan.IdSemakan))
                                .ToListAsync();

                            foreach (var kesalahan in kesalahanRecords)
                            {
                                kesalahan.IdSemakan = existingSemakan.IdSemakan;
                                kesalahan.Exclude = true;

                                // UPDATE SYRT AND JAB FROM ORIGINAL RECORD
                                var originalKesalahanRecord = originalKesalahanCutiLookup[(kesalahan.IdStaff, kesalahan.Trk.Date)].FirstOrDefault();
                                if (originalKesalahanRecord != null)
                                {
                                    kesalahan.Syrt = originalKesalahanRecord.Syrt;
                                    kesalahan.Jab = originalKesalahanRecord.Jab;
                                }
                                updatedCount++;
                            }
                            if (kesalahanRecords.Any())
                                _context.tbl_ATTKesalahan.UpdateRange(kesalahanRecords);
                            await _context.SaveChangesAsync();
                        }
                    }


                    // === 2. PROCESS BORANG A ===
                    var borangAQuery = from kesalahan in _context.tbl_ATTKesalahan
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
                                           kesalahan.JenisKesalahan, // Add this to get the JenisKesalahan
                                           AplikasiName = "Borang A",
                                           IdAplikasi = borangA.IdAplikasi,
                                           borangA.Catatan
                                       };

                    if (!string.IsNullOrEmpty(searchIdStaff))
                        borangAQuery = borangAQuery.Where(x => x.IdStaff.Contains(searchIdStaff));
                    if (!string.IsNullOrEmpty(searchNama))
                        borangAQuery = borangAQuery.Where(x => x.Name.Contains(searchNama));

                    if (SelectedUserIds != null && SelectedUserIds.Any())
                    {
                        borangAQuery = borangAQuery.Where(x => SelectedUserIds.Contains(x.IdStaff));
                    }

                    if (dateFrom.HasValue)
                        borangAQuery = borangAQuery.Where(x => x.Trk.Date >= dateFrom.Value.Date);
                    if (dateTo.HasValue)
                        borangAQuery = borangAQuery.Where(x => x.Trk.Date <= dateTo.Value.Date);

                    var borangAResults = await borangAQuery.ToListAsync();

                    // Pre-fetch all existing semakan records for Borang A to avoid N+1 queries
                    var borangAStaffIds = borangAResults.Select(r => r.IdStaff).Distinct().ToList();

                    var existingSemakanBorangAAll = await _context.tbl_ATTSemakanV1
                        .Where(x => borangAStaffIds.Contains(x.IdStaff) &&
                                    x.AplikasiName == "Borang A" &&
                                    x.IdProfile == SelectedRecordId)
                        .ToListAsync();

                    var existingSemakanBorangAByUser = existingSemakanBorangAAll
                        .Where(x => x.UpdatedBy == loggedInUsername)
                        .ToLookup(x => (x.IdStaff, x.Trk.Date, x.IdAplikasi));

                    var existingSemakanBorangAByOther = existingSemakanBorangAAll
                        .Where(x => x.UpdatedBy != loggedInUsername)
                        .ToLookup(x => (x.IdStaff, x.Trk.Date, x.IdAplikasi));

                    // Pre-fetch all v_HRA_AttKesalahan records for Borang A lookup
                    var allOriginalKesalahanBorangA = await _context.v_HRA_AttKesalahan
                        .Where(v => borangAStaffIds.Contains(v.idstaff))
                        .ToListAsync();
                    var originalKesalahanBorangALookup = allOriginalKesalahanBorangA
                        .ToLookup(v => (v.idstaff, v.Tarikh.Date));

                    foreach (var match in borangAResults)
                    {
                        var key = (match.IdStaff, match.Trk.Date, match.IdAplikasi);
                        var existingSemakan = existingSemakanBorangAByUser[key].FirstOrDefault();

                        if (existingSemakan == null)
                        {
                            var newSemakan = new tbl_ATTSemakanV1
                            {
                                IdStaff = match.IdStaff,
                                Name = match.Name,
                                Trk = match.Trk,
                                AplikasiName = "Borang A",
                                IdAplikasi = match.IdAplikasi,
                                Catatan = match.Catatan,
                                UpdatedBy = loggedInUsername,
                                IdProfile = SelectedRecordId
                            };
                            _context.tbl_ATTSemakanV1.Add(newSemakan);
                            await _context.SaveChangesAsync();
                            insertedBorangACount++;

                            // UPDATE ALL KESALAHAN RECORDS FOR THIS STAFF AND DATE
                            var kesalahanRecords = await _context.tbl_ATTKesalahan
                                .Where(k => k.IdStaff == match.IdStaff &&
                                           k.Trk.Date == match.Trk.Date &&
                                            k.IdProfile == SelectedRecordId &&
                                           k.IdSemakan == null)
                                .ToListAsync();

                            foreach (var kesalahan in kesalahanRecords)
                            {
                                // SPECIAL HANDLING FOR "Balik Awal" - NO IdSemakan, Exclude = false
                                if (kesalahan.JenisKesalahan == "Balik Awal")
                                {
                                    kesalahan.IdSemakan = null;
                                    kesalahan.Exclude = null; //false

                                }
                                else
                                {
                                    kesalahan.IdSemakan = newSemakan.IdSemakan;
                                    kesalahan.Exclude = true;
                                }

                                // UPDATE SYRT AND JAB FROM ORIGINAL RECORD
                                var originalKesalahanRecord = originalKesalahanBorangALookup[(kesalahan.IdStaff, kesalahan.Trk.Date)].FirstOrDefault();
                                if (originalKesalahanRecord != null)
                                {
                                    kesalahan.Syrt = originalKesalahanRecord.Syrt;
                                    kesalahan.Jab = originalKesalahanRecord.Jab;
                                }
                                updatedCount++;
                            }
                            if (kesalahanRecords.Any())
                                _context.tbl_ATTKesalahan.UpdateRange(kesalahanRecords);
                            await _context.SaveChangesAsync();
                        }
                        else
                        {
                            // HANDLE EXISTING SEMAKAN - UPDATE KESALAHAN RECORDS
                            bool needUpdate = false;
                            if (existingSemakan.Catatan != match.Catatan)
                            {
                                existingSemakan.Catatan = match.Catatan;
                                needUpdate = true;
                            }
                            if (existingSemakan.Name != match.Name)
                            {
                                existingSemakan.Name = match.Name;
                                needUpdate = true;
                            }

                            if (needUpdate)
                            {
                                _context.tbl_ATTSemakanV1.Update(existingSemakan);
                                updatedCount++;
                            }

                            // Update kesalahan records that don't have this IdSemakan yet
                            var kesalahanRecords = await _context.tbl_ATTKesalahan
                                .Where(k => k.IdStaff == match.IdStaff &&
                                           k.Trk.Date == match.Trk.Date &&
                                            k.IdProfile == SelectedRecordId &&
                                           (k.IdSemakan == null || k.IdSemakan != existingSemakan.IdSemakan))
                                .ToListAsync();

                            foreach (var kesalahan in kesalahanRecords)
                            {
                                // SPECIAL HANDLING FOR "Balik Awal" - NO IdSemakan, Exclude = false
                                if (kesalahan.JenisKesalahan == "Balik Awal")
                                {
                                    kesalahan.IdSemakan = null;
                                    kesalahan.Exclude = null;
                                }
                                else
                                {
                                    kesalahan.IdSemakan = existingSemakan.IdSemakan;
                                    kesalahan.Exclude = true;
                                }

                                // UPDATE SYRT AND JAB FROM ORIGINAL RECORD
                                var originalKesalahanRecord = originalKesalahanBorangALookup[(kesalahan.IdStaff, kesalahan.Trk.Date)].FirstOrDefault();
                                if (originalKesalahanRecord != null)
                                {
                                    kesalahan.Syrt = originalKesalahanRecord.Syrt;
                                    kesalahan.Jab = originalKesalahanRecord.Jab;
                                }
                                updatedCount++;
                            }
                            if (kesalahanRecords.Any())
                                _context.tbl_ATTKesalahan.UpdateRange(kesalahanRecords);
                            await _context.SaveChangesAsync();
                        }
                    }

                    // === 3. PROCESS BORANG C ===
                    var borangCQuery = from kesalahan in _context.tbl_ATTKesalahan
                                       join borangC in _context.v_HRA_ATTSemakan_BorangC
                                       on new
                                       {
                                           IdStaff = kesalahan.IdStaff,
                                           Tarikh = kesalahan.Trk.Date
                                       }
                                       equals new
                                       {
                                           IdStaff = borangC.nopekerja,
                                           Tarikh = borangC.TrkAduan.Date
                                       }
                                       select new
                                       {
                                           KesalahanId = kesalahan.Id,
                                           kesalahan.IdStaff,
                                           kesalahan.Name,
                                           kesalahan.Trk,
                                           kesalahan.IdSemakan,
                                           AplikasiName = "Borang C",
                                           IdAplikasi = borangC.id,
                                           borangC.Catatan
                                       };

                    // Apply filters
                    if (!string.IsNullOrEmpty(searchIdStaff))
                        borangCQuery = borangCQuery.Where(x => x.IdStaff.Contains(searchIdStaff));
                    if (SelectedUserIds != null && SelectedUserIds.Any())
                        borangCQuery = borangCQuery.Where(x => SelectedUserIds.Contains(x.IdStaff));
                    if (!string.IsNullOrEmpty(searchNama))
                        borangCQuery = borangCQuery.Where(x => x.Name.Contains(searchNama));
                    if (dateFrom.HasValue)
                        borangCQuery = borangCQuery.Where(x => x.Trk.Date >= dateFrom.Value.Date);
                    if (dateTo.HasValue)
                        borangCQuery = borangCQuery.Where(x => x.Trk.Date <= dateTo.Value.Date);

                    var matchResults = await borangCQuery.ToListAsync();

                    // Pre-fetch all existing semakan records for Borang C to avoid N+1 queries
                    var borangCStaffIds = matchResults.Select(r => r.IdStaff).Distinct().ToList();

                    var existingSemakanBorangCAll = await _context.tbl_ATTSemakanV1
                        .Where(x => borangCStaffIds.Contains(x.IdStaff) &&
                                    x.AplikasiName == "Borang C" &&
                                    x.IdProfile == SelectedRecordId &&
                                    x.UpdatedBy == loggedInUsername)
                        .ToListAsync();

                    var existingSemakanBorangCLookup = existingSemakanBorangCAll
                        .ToLookup(x => (x.IdStaff, x.Trk.Date, x.IdAplikasi));

                    // Pre-fetch all v_HRA_AttKesalahan records for Borang C lookup
                    var allOriginalKesalahanBorangC = await _context.v_HRA_AttKesalahan
                        .Where(v => borangCStaffIds.Contains(v.idstaff))
                        .ToListAsync();
                    var originalKesalahanBorangCLookup = allOriginalKesalahanBorangC
                        .ToLookup(v => (v.idstaff, v.Tarikh.Date));

                    try
                    {
                        foreach (var match in matchResults)
                        {
                            var key = (match.IdStaff, match.Trk.Date, match.IdAplikasi);
                            var existingSemakanForThisUser = existingSemakanBorangCLookup[key].FirstOrDefault();

                            if (existingSemakanForThisUser == null)
                            {
                                var newSemakan = new tbl_ATTSemakanV1
                                {
                                    IdStaff = match.IdStaff,
                                    Name = match.Name,
                                    Trk = match.Trk,
                                    AplikasiName = match.AplikasiName,
                                    IdAplikasi = match.IdAplikasi,
                                    Catatan = match.Catatan,
                                    UpdatedBy = loggedInUsername,
                                    IdProfile = SelectedRecordId
                                };
                                _context.tbl_ATTSemakanV1.Add(newSemakan);
                                await _context.SaveChangesAsync();
                                insertedBorangCCount++;

                                // Update related kesalahan records
                                var kesalahanRecords = await _context.tbl_ATTKesalahan
                                    .Where(k => k.IdStaff == match.IdStaff &&
                                                k.Trk.Date == match.Trk.Date &&
                                                 k.IdProfile == SelectedRecordId &&
                                                k.IdSemakan == null)
                                    .ToListAsync();

                                foreach (var kesalahan in kesalahanRecords)
                                {
                                    kesalahan.IdSemakan = newSemakan.IdSemakan;
                                    kesalahan.Exclude = true;

                                    var originalKesalahanRecord = originalKesalahanBorangCLookup[(kesalahan.IdStaff, kesalahan.Trk.Date)].FirstOrDefault();
                                    if (originalKesalahanRecord != null)
                                    {
                                        kesalahan.Syrt = originalKesalahanRecord.Syrt;
                                        kesalahan.Jab = originalKesalahanRecord.Jab;
                                    }

                                    updatedCount++;
                                }
                                if (kesalahanRecords.Any())
                                    _context.tbl_ATTKesalahan.UpdateRange(kesalahanRecords);

                                await _context.SaveChangesAsync();
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        throw;
                    }

                    // === 4. PROCESS BORANG TUGASAN (Staff Match) ===
                    var allKesalahan = await _context.tbl_ATTKesalahan
                .Where(k =>
          (string.IsNullOrEmpty(searchIdStaff) || k.IdStaff.Contains(searchIdStaff)) &&
          (SelectedUserIds == null || !SelectedUserIds.Any() || SelectedUserIds.Contains(k.IdStaff)))
      .ToListAsync();

                    var allTugasan = await _context.v_HRA_ATTSemakan_BorangTugasan
                        .Where(t =>
                            (string.IsNullOrEmpty(searchIdStaff) || t.NoPekerja.Contains(searchIdStaff)) &&
                            (SelectedUserIds == null || !SelectedUserIds.Any() || SelectedUserIds.Contains(t.NoPekerja)))
                        .ToListAsync();

                    // Pre-fetch all existing semakan for Borang Tugasan to avoid N+1 queries in loop
                    var tugasanStaffIds = allTugasan.Select(t => t.NoPekerja.Trim().ToLower()).Distinct().ToList();

                    var existingSemakanTugasanAll = await _context.tbl_ATTSemakanV1
                        .Where(s => s.IdProfile == SelectedRecordId &&
                                    s.UpdatedBy == loggedInUsername)
                        .ToListAsync();

                    var existingSemakanTugasanLookup = existingSemakanTugasanAll
                        .ToLookup(s => (s.IdStaff.Trim().ToLower(), s.Trk.Date, s.IdAplikasi));

                    // Pre-fetch all v_HRA_AttKesalahan records for Tugasan lookup
                    var allOriginalKesalahanTugasan = await _context.v_HRA_AttKesalahan
                        .Where(v => allKesalahan.Select(k => k.IdStaff).Distinct().Contains(v.idstaff))
                        .ToListAsync();
                    var originalKesalahanTugasanLookup = allOriginalKesalahanTugasan
                        .ToLookup(v => (v.idstaff, v.Tarikh.Date));

                    foreach (var tugasan in allTugasan)
                    {
                        var matchedKesalahanList = allKesalahan
                            .Where(k => k.IdStaff.Trim().ToLower() == tugasan.NoPekerja.Trim().ToLower()
                                     && k.Trk.Date >= tugasan.TarikhMula.Date
                                     && k.IdProfile == SelectedRecordId
                                     && k.Trk.Date <= tugasan.TarikhTamat.Date)
                            .ToList();

                        if (matchedKesalahanList.Any())
                        {
                            double bilHari = (double)(tugasan.TarikhTamat - tugasan.TarikhMula).TotalDays + 1;

                            var tugasanKey = (tugasan.NoPekerja.Trim().ToLower(), tugasan.TarikhMula.Date, tugasan.IDTugasan);
                            var existingSemakan = existingSemakanTugasanLookup[tugasanKey].FirstOrDefault();

                            if (existingSemakan != null)
                            {
                                // Update existing record logic remains the same
                                existingSemakan.Name = matchedKesalahanList.First().Name;
                                existingSemakan.AplikasiName = "Borang Tugasan";
                                existingSemakan.IdAplikasi = tugasan.IDTugasan;
                                existingSemakan.Catatan = tugasan.Catatan;
                                existingSemakan.TarikhMula = tugasan.TarikhMula;
                                existingSemakan.TarikhTamat = tugasan.TarikhTamat;
                                existingSemakan.BilHari = bilHari;
                                _context.tbl_ATTSemakanV1.Update(existingSemakan);
                            }
                            else
                            {
                                // This will create new record regardless of whether other UpdatedBy exists
                                existingSemakan = new tbl_ATTSemakanV1
                                {
                                    IdStaff = tugasan.NoPekerja,
                                    Name = matchedKesalahanList.First().Name,
                                    Trk = tugasan.TarikhMula,
                                    AplikasiName = "Borang Tugasan",
                                    IdAplikasi = tugasan.IDTugasan,
                                    Catatan = tugasan.Catatan,
                                    TarikhMula = tugasan.TarikhMula,
                                    TarikhTamat = tugasan.TarikhTamat,
                                    BilHari = bilHari,
                                    UpdatedBy = loggedInUsername,
                                    IdProfile = SelectedRecordId
                                };
                                await _context.tbl_ATTSemakanV1.AddAsync(existingSemakan);
                                insertedTugasanCount++;
                            }

                            await _context.SaveChangesAsync();

                            // UPDATE ALL MATCHING KESALAHAN RECORDS
                            // Pre-fetch all kesalahan records that need updating for this tugasan
                            var kesalahanStaffIds = matchedKesalahanList.Select(k => k.IdStaff).Distinct().ToList();
                            var kesalahanDates = matchedKesalahanList.Select(k => k.Trk.Date).Distinct().ToList();

                            var kesalahanToUpdateList = await _context.tbl_ATTKesalahan
                                .Where(k => kesalahanStaffIds.Contains(k.IdStaff) &&
                                           k.IdSemakan == null)
                                .ToListAsync();

                            var kesalahanToUpdateLookup = kesalahanToUpdateList
                                .ToLookup(k => (k.IdStaff, k.Trk.Date));

                            var updatedKesalahanList = new List<tbl_ATTKesalahan>();
                            foreach (var kesalahan in matchedKesalahanList)
                            {
                                var kesalahanToUpdate = kesalahanToUpdateLookup[(kesalahan.IdStaff, kesalahan.Trk.Date)].FirstOrDefault();

                                if (kesalahanToUpdate != null)
                                {
                                    kesalahanToUpdate.IdSemakan = existingSemakan.IdSemakan;
                                    kesalahanToUpdate.Exclude = true;
                                    // UPDATE SYRT AND JAB FROM ORIGINAL RECORD
                                    var originalKesalahanRecord = originalKesalahanTugasanLookup[(kesalahanToUpdate.IdStaff, kesalahanToUpdate.Trk.Date)].FirstOrDefault();
                                    if (originalKesalahanRecord != null)
                                    {
                                        kesalahanToUpdate.Syrt = originalKesalahanRecord.Syrt;
                                        kesalahanToUpdate.Jab = originalKesalahanRecord.Jab;
                                    }
                                    updatedKesalahanList.Add(kesalahanToUpdate);
                                    updatedCount++;
                                }
                            }
                            if (updatedKesalahanList.Any())
                                _context.tbl_ATTKesalahan.UpdateRange(updatedKesalahanList);
                            await _context.SaveChangesAsync();
                        }
                    }


                    // === 5. PROCESS CUTI SKOKRAF ===
                    var cutiSkokrafQuery = from kesalahan in _context.tbl_ATTKesalahan
                                           join cutiSkokraf in _context.v_HRA_ATTSemakan_CutiSkokraf
                                           on kesalahan.IdStaff equals cutiSkokraf.KeyCode
                                           join att in _context.v_HRA_AttKesalahan
                                           on new { IdStaff = kesalahan.IdStaff, Tarikh = kesalahan.Trk.Date }
                                           equals new { IdStaff = att.idstaff, Tarikh = att.Tarikh.Date }
                                           // Check if kesalahan.Trk falls within the leave date range
                                           where kesalahan.Trk.Date >= cutiSkokraf.StartDate.Date &&
                                                 kesalahan.Trk.Date <= cutiSkokraf.EndDate.Date
                                           select new
                                           {
                                               KesalahanId = kesalahan.Id,
                                               kesalahan.IdStaff,
                                               kesalahan.Name,
                                               kesalahan.Trk,
                                               kesalahan.IdSemakan,
                                               AplikasiName = "Cuti Skokraf",
                                               IdAplikasi = cutiSkokraf.id,
                                               Catatan = cutiSkokraf.NofDays == 0.5 ? $"Half Day Leave - {cutiSkokraf.Stgh}" : "Full Day Leave",
                                               TarikhMula = cutiSkokraf.StartDate,
                                               TarikhTamat = cutiSkokraf.EndDate,
                                               BilHari = cutiSkokraf.NofDays,

                                               //CUTI PAGI , KERJA PETANG
                                               // ValInNew logic - automatic calculation based on roster time
                                               ValInNew = cutiSkokraf.NofDays == 0.5
    ? (cutiSkokraf.Stgh == "Pagi"
        ? att.valIn + 300  // Start after lunch (5 hours later)
        : att.valIn)       // Start normal time
    : att.valIn,


                                               //CUTI PETANG, KERJA PAGI
                                               // ValOutNew logic - automatic calculation based on roster time
                                               ValOutNew = cutiSkokraf.NofDays == 0.5
                                                   ? (cutiSkokraf.Stgh == "Petang"
                                                       ? att.valIn + 240  // Add 4 hours from start time for afternoon leave
                                                       : att.valOut)      // Keep original time for morning leave
                                                   : att.valOut,

                                               ACTValInNew = att.ACTValIn,
                                               ACTValOutNew = att.ACTValOut,
                                               // Include staff details for penalty records
                                               Syrt = att.Syrt,
                                               Jab = att.Jab,
                                               Bhgn = att.Bhgn,
                                               Jaw = att.Jaw
                                           };

                    cutiSkokrafQuery = cutiSkokrafQuery.Where(x =>
                    (string.IsNullOrEmpty(searchIdStaff) || x.IdStaff.Contains(searchIdStaff)) &&
                    (SelectedUserIds == null || !SelectedUserIds.Any() || SelectedUserIds.Contains(x.IdStaff))
                    );


                    if (!string.IsNullOrEmpty(searchIdStaff))
                        cutiSkokrafQuery = cutiSkokrafQuery.Where(x => x.IdStaff.Contains(searchIdStaff));

                    if (!string.IsNullOrEmpty(searchNama))
                        cutiSkokrafQuery = cutiSkokrafQuery.Where(x => x.Name.Contains(searchNama));
                    if (dateFrom.HasValue)
                        cutiSkokrafQuery = cutiSkokrafQuery.Where(x => x.Trk.Date >= dateFrom.Value.Date);
                    if (dateTo.HasValue)
                        cutiSkokrafQuery = cutiSkokrafQuery.Where(x => x.Trk.Date <= dateTo.Value.Date);

                    // IMPORTANT: Group by leave application AND individual date to handle multi-day leaves properly
                    var distinctMatches = await cutiSkokrafQuery
                       .GroupBy(x => new { x.IdStaff, x.TarikhMula, x.TarikhTamat, x.AplikasiName, x.Trk.Date }) // Added Trk.Date
                       .Select(g => g.First())
                       .ToListAsync();

                    // Pre-fetch all existing semakan records for Cuti Skokraf to avoid N+1 queries
                    var cutiSkokrafStaffIds = distinctMatches.Select(m => m.IdStaff).Distinct().ToList();

                    var existingSemakanCutiSkokrafAll = await _context.tbl_ATTSemakanV1
                        .Where(x => cutiSkokrafStaffIds.Contains(x.IdStaff) &&
                                    x.AplikasiName == "Cuti Skokraf" &&
                                    x.IdProfile == SelectedRecordId &&
                                    x.UpdatedBy == loggedInUsername &&
                                    x.TarikhMula.HasValue && x.TarikhTamat.HasValue)
                        .ToListAsync();

                    var existingSemakanCutiSkokrafLookup = existingSemakanCutiSkokrafAll
                        .ToLookup(x => (x.IdStaff, TarikhMula: x.TarikhMula.Value.Date, TarikhTamat: x.TarikhTamat.Value.Date));

                    // Pre-fetch duplicate cuti records counts to avoid N+1 queries
                    var allCutiSkokrafRecords = await _context.v_HRA_ATTSemakan_CutiSkokraf
                        .Where(c => cutiSkokrafStaffIds.Contains(c.KeyCode))
                        .ToListAsync();

                    // Pre-fetch existing penalty records for Cuti Skokraf to avoid N+1 queries
                    var allExistingPenalties = await _context.tbl_ATTKesalahan
                        .Where(k => cutiSkokrafStaffIds.Contains(k.IdStaff) &&
                                    k.IdProfile == SelectedRecordId &&
                                    (k.JenisKesalahan == "Datang Lewat" ||
                                     k.JenisKesalahan == "Balik Awal" ||
                                     k.JenisKesalahan == "Ponteng Separuh Hari (TimeIn)" ||
                                     k.JenisKesalahan == "Ponteng Separuh Hari (TimeOut)"))
                        .ToListAsync();

                    var existingPenaltiesLookup = allExistingPenalties
                        .ToLookup(k => (k.IdStaff, k.Trk.Date, k.JenisKesalahan, k.IdSemakan));

                    foreach (var match in distinctMatches)
                    {
                        // Check for semakan record for this specific date within the leave period
                        var semakanKey = (match.IdStaff, TarikhMula: match.TarikhMula.Date, TarikhTamat: match.TarikhTamat.Date);
                        var existingSemakan = existingSemakanCutiSkokrafLookup[semakanKey].FirstOrDefault();

                        tbl_ATTSemakanV1 semakanRecord;
                        if (existingSemakan == null)
                        {
                            // Create new semakan record (only once per leave application)
                            semakanRecord = new tbl_ATTSemakanV1
                            {
                                IdStaff = match.IdStaff,
                                Name = match.Name,
                                Trk = match.Trk, // This will be the current processing date
                                AplikasiName = match.AplikasiName,
                                IdAplikasi = match.IdAplikasi,
                                Catatan = match.Catatan,
                                TarikhMula = match.TarikhMula,
                                TarikhTamat = match.TarikhTamat,
                                BilHari = match.BilHari,
                                valInNEW = match.ValInNew,
                                valOutNEW = match.ValOutNew,
                                ACTValInNEW = match.ACTValInNew,
                                ACTValOutNEW = match.ACTValOutNew,
                                UpdatedBy = loggedInUsername,
                                IdProfile = SelectedRecordId
                            };

                            _context.tbl_ATTSemakanV1.Add(semakanRecord);
                            await _context.SaveChangesAsync();
                            insertedCutiSkokrafCount++;
                        }
                        else
                        {
                            // Update existing semakan record if needed
                            semakanRecord = existingSemakan;
                            bool needUpdate = false;

                            if (existingSemakan.IdAplikasi != match.IdAplikasi)
                            {
                                existingSemakan.IdAplikasi = match.IdAplikasi;
                                needUpdate = true;
                            }
                            if (existingSemakan.Catatan != match.Catatan)
                            {
                                existingSemakan.Catatan = match.Catatan;
                                needUpdate = true;
                            }
                            if (existingSemakan.Name != match.Name)
                            {
                                existingSemakan.Name = match.Name;
                                needUpdate = true;
                            }
                            if (existingSemakan.valInNEW != match.ValInNew)
                            {
                                existingSemakan.valInNEW = match.ValInNew;
                                needUpdate = true;
                            }
                            if (existingSemakan.valOutNEW != match.ValOutNew)
                            {
                                existingSemakan.valOutNEW = match.ValOutNew;
                                needUpdate = true;
                            }
                            if (existingSemakan.ACTValInNEW != match.ACTValInNew)
                            {
                                existingSemakan.ACTValInNEW = match.ACTValInNew;
                                needUpdate = true;
                            }
                            if (existingSemakan.ACTValOutNEW != match.ACTValOutNew)
                            {
                                existingSemakan.ACTValOutNEW = match.ACTValOutNew;
                                needUpdate = true;
                            }

                            if (needUpdate)
                            {
                                _context.tbl_ATTSemakanV1.Update(existingSemakan);
                                await _context.SaveChangesAsync();
                            }
                        }

                        // NEW LOGIC: CHECK FOR DUPLICATE DATES AND HANDLE SPECIFIC VIOLATIONS
                        // Check if there are multiple Cuti Skokraf records for the same date
                        var duplicateCutiRecords = allCutiSkokrafRecords
                            .Count(c => c.KeyCode == match.IdStaff &&
                                       c.StartDate.Date <= match.Trk.Date &&
                                       c.EndDate.Date >= match.Trk.Date);

                        bool hasDuplicateDate = duplicateCutiRecords > 1;

                        var kesalahanRecords = await _context.tbl_ATTKesalahan
       .Where(k => k.IdStaff == match.IdStaff &&
                  k.Trk.Date == match.Trk.Date && // Process for the specific date
                  (k.IdSemakan == null || k.IdSemakan != semakanRecord.IdSemakan) &&
                  k.IdProfile == SelectedRecordId)
       .ToListAsync();

                        foreach (var kesalahan in kesalahanRecords)
                        {
                            // SPECIAL HANDLING FOR DUPLICATE DATES
                            if (hasDuplicateDate && (kesalahan.JenisKesalahan == "Datang Lewat" || kesalahan.JenisKesalahan == "Balik Awal"))
                            {
                                // For duplicate dates with "Datang Lewat" or "Balik Awal", do NOT add IdSemakan and set Exclude to False
                                kesalahan.IdSemakan = null;
                                kesalahan.Exclude = null;
                            }
                            else
                            {
                                kesalahan.IdSemakan = semakanRecord.IdSemakan;
                                kesalahan.Exclude = true;
                            }

                            // Update staff details if missing
                            if (string.IsNullOrEmpty(kesalahan.Syrt)) kesalahan.Syrt = match.Syrt ?? "";
                            if (string.IsNullOrEmpty(kesalahan.Jab)) kesalahan.Jab = match.Jab ?? "";
                            if (string.IsNullOrEmpty(kesalahan.Bhgn)) kesalahan.Bhgn = match.Bhgn ?? "";
                            if (string.IsNullOrEmpty(kesalahan.Jaw)) kesalahan.Jaw = match.Jaw ?? "";

                            updatedCount++;
                        }
                        if (kesalahanRecords.Any())
                        {
                            _context.tbl_ATTKesalahan.UpdateRange(kesalahanRecords);
                            await _context.SaveChangesAsync();
                        }

                        // CHECK IF ATTENDANCE IS BETTER THAN EXPECTED (SHOULD REMOVE RECORDS) - Only if NOT duplicate date
                        bool shouldRemoveRecord = false;

                        if (!hasDuplicateDate && match.ACTValInNew.HasValue && match.ACTValOutNew.HasValue &&
                            match.ValInNew.HasValue && match.ValOutNew.HasValue)
                        {
                            // Check if came earlier than expected AND left later than expected
                            bool cameEarlier = match.ACTValInNew.Value < match.ValInNew.Value;
                            bool leftLater = match.ACTValOutNew.Value > match.ValOutNew.Value;

                            if (cameEarlier && leftLater)
                            {
                                shouldRemoveRecord = true;
                            }
                        }

                        if (shouldRemoveRecord)
                        {
                            // REMOVE KESALAHAN RECORDS FOR THIS STAFF AND DATE
                            var kesalahanToRemove = await _context.tbl_ATTKesalahan
      .Where(k => k.IdStaff == match.IdStaff &&
                 k.Trk.Date == match.Trk.Date &&
                 k.IdSemakan == semakanRecord.IdSemakan &&
                 k.IdProfile == SelectedRecordId)
      .ToListAsync();

                            if (kesalahanToRemove.Any())
                            {
                                _context.tbl_ATTKesalahan.RemoveRange(kesalahanToRemove);
                                await _context.SaveChangesAsync();
                            }

                            // REMOVE SEMAKAN RECORD
                            _context.tbl_ATTSemakanV1.Remove(semakanRecord);
                            await _context.SaveChangesAsync();
                        }
                        else
                        {
                            // ENHANCED PENALTY RECORDS CREATION WITH PONTENG SEPARUH HARI DETECTION
                            if (!hasDuplicateDate && match.BilHari == 0.5 && match.ACTValInNew.HasValue && match.ACTValOutNew.HasValue &&
                                match.ValInNew.HasValue && match.ValOutNew.HasValue)
                            {
                                var penaltyRecords = new List<tbl_ATTKesalahan>();

                                // SPECIAL CASE: Check if came earlier AND left later (good performance)
                                bool cameEarlier = match.ACTValInNew.Value < match.ValInNew.Value;
                                bool leftLater = match.ACTValOutNew.Value > match.ValOutNew.Value;

                                if (cameEarlier && leftLater)
                                {
                                    // Staff performed better than expected - keep IdSemakan and set Exclude = true

                                    // Update existing kesalahan records to keep IdSemakan and set Exclude = true
                                    var existingKesalahan = await _context.tbl_ATTKesalahan
     .Where(k => k.IdStaff == match.IdStaff &&
                k.Trk.Date == match.Trk.Date &&
                (k.IdSemakan == null || k.IdSemakan != semakanRecord.IdSemakan) &&
                k.IdProfile == SelectedRecordId)
     .ToListAsync();


                                    foreach (var kesalahan in existingKesalahan)
                                    {
                                        kesalahan.IdSemakan = semakanRecord.IdSemakan;
                                        kesalahan.Exclude = true;
                                    }

                                    if (existingKesalahan.Any())
                                    {
                                        _context.tbl_ATTKesalahan.UpdateRange(existingKesalahan);
                                        await _context.SaveChangesAsync();
                                    }
                                }
                                else
                                {
                                    // CHECK FOR MORNING VIOLATIONS (LATE ARRIVAL)
                                    if (match.ACTValInNew > match.ValInNew)
                                    {
                                        var violation = match.ACTValInNew.Value - match.ValInNew.Value;
                                        string jenisKesalahan;

                                        // Determine violation type based on duration
                                        if (violation > 120) // More than 2 hours
                                        {
                                            jenisKesalahan = "Ponteng Separuh Hari (TimeIn)";
                                        }
                                        else
                                        {
                                            jenisKesalahan = "Datang Lewat";
                                        }

                                        // Check if penalty record already exists (use pre-fetched lookup)
                                        var penaltyKey = (match.IdStaff, match.Trk.Date, jenisKesalahan, (int?)semakanRecord.IdSemakan);
                                        var existingPenalty = existingPenaltiesLookup[penaltyKey].FirstOrDefault();

                                        if (existingPenalty == null)
                                        {
                                            penaltyRecords.Add(new tbl_ATTKesalahan
                                            {
                                                IdStaff = match.IdStaff,
                                                Name = match.Name,
                                                Trk = match.Trk,
                                                JenisKesalahan = jenisKesalahan,
                                                Exclude = null, // Set to null for penalty records
                                                IdSemakan = semakanRecord.IdSemakan,
                                                Syrt = match.Syrt ?? "",
                                                Jab = match.Jab ?? "",
                                                Bhgn = match.Bhgn ?? "",
                                                Jaw = match.Jaw ?? "",
                                                IdProfile = SelectedRecordId
                                            });
                                        }
                                    }

                                    // CHECK FOR EVENING VIOLATIONS (EARLY DEPARTURE)
                                    if (match.ACTValOutNew < match.ValOutNew)
                                    {
                                        var violation = match.ValOutNew.Value - match.ACTValOutNew.Value;
                                        string jenisKesalahan;

                                        // Determine violation type based on duration
                                        if (violation > 120) // More than 2 hours
                                        {
                                            jenisKesalahan = "Ponteng Separuh Hari (TimeOut)";
                                        }
                                        else
                                        {
                                            jenisKesalahan = "Balik Awal";
                                        }

                                        // Check if penalty record already exists (use pre-fetched lookup)
                                        var penaltyKey = (match.IdStaff, match.Trk.Date, jenisKesalahan, (int?)semakanRecord.IdSemakan);
                                        var existingPenalty = existingPenaltiesLookup[penaltyKey].FirstOrDefault();

                                        if (existingPenalty == null)
                                        {
                                            penaltyRecords.Add(new tbl_ATTKesalahan
                                            {
                                                IdStaff = match.IdStaff,
                                                Name = match.Name,
                                                Trk = match.Trk,
                                                JenisKesalahan = jenisKesalahan,
                                                Exclude = null, // Set to null for penalty records
                                                IdSemakan = semakanRecord.IdSemakan,
                                                Syrt = match.Syrt ?? "",
                                                Jab = match.Jab ?? "",
                                                Bhgn = match.Bhgn ?? "",
                                                Jaw = match.Jaw ?? "",
                                                IdProfile = SelectedRecordId
                                            });
                                        }
                                    }

                                    // Add penalty records if any
                                    if (penaltyRecords.Any())
                                    {
                                        _context.tbl_ATTKesalahan.AddRange(penaltyRecords);
                                        await _context.SaveChangesAsync();
                                    }
                                }
                            }
                        }
                    }

                    // ENHANCED LOGIC FOR EXISTING "Ponteng Separuh Hari" RECORDS - NEW SCENARIO
                    var pontengSeparuhHariRecords = await _context.tbl_ATTKesalahan
      .Where(k => (k.JenisKesalahan == "Ponteng Separuh Hari (TimeIn)" ||
                   k.JenisKesalahan == "Ponteng Separuh Hari (TimeOut)") &&
                  k.IdProfile == SelectedRecordId)
      .ToListAsync();

                    // Pre-fetch all semakan records needed for ponteng processing to avoid N+1
                    var pontengSemakanIds = pontengSeparuhHariRecords
                        .Where(k => k.IdSemakan.HasValue)
                        .Select(k => k.IdSemakan.Value)
                        .Distinct()
                        .ToList();

                    var pontengSemakanRecords = await _context.tbl_ATTSemakanV1
                        .Where(s => pontengSemakanIds.Contains(s.IdSemakan) &&
                                    s.IdProfile == SelectedRecordId)
                        .ToListAsync();

                    var pontengSemakanLookup = pontengSemakanRecords
                        .ToDictionary(s => s.IdSemakan);

                    foreach (var kesalahan in pontengSeparuhHariRecords)
                    {
                        tbl_ATTSemakanV1 semakan = null;
                        if (kesalahan.IdSemakan.HasValue)
                        {
                            pontengSemakanLookup.TryGetValue(kesalahan.IdSemakan.Value, out semakan);
                        }

                        if (semakan == null)
                        {
                            continue;
                        }

                        var newKesalahanRecords = new List<tbl_ATTKesalahan>();

                        // CHECK FOR PONTENG SEPARUH HARI (TIMEIN) VIOLATIONS
                        if (kesalahan.JenisKesalahan == "Ponteng Separuh Hari (TimeIn)" &&
                            semakan.ACTValInNEW.HasValue && semakan.valInNEW.HasValue)
                        {
                            if (semakan.ACTValInNEW.Value > semakan.valInNEW.Value)
                            {
                                var violation = semakan.ACTValInNEW.Value - semakan.valInNEW.Value;

                                if (violation <= 120) // 2 hours or less
                                {
                                    // Keep the original record but update it
                                    kesalahan.IdSemakan = semakan.IdSemakan; // Keep IdSemakan
                                    kesalahan.Exclude = true; // Set Exclude = True

                                    // Create new "Datang Lewat" record
                                    var datangLewatRecord = new tbl_ATTKesalahan
                                    {
                                        IdStaff = kesalahan.IdStaff,
                                        Name = kesalahan.Name,
                                        Trk = kesalahan.Trk,
                                        JenisKesalahan = "Datang Lewat",
                                        Exclude = null, // New violation record
                                        IdSemakan = null, // No semakan link for new violation
                                        Syrt = kesalahan.Syrt ?? "",
                                        Jab = kesalahan.Jab ?? "",
                                        Bhgn = kesalahan.Bhgn ?? "",
                                        Jaw = kesalahan.Jaw ?? "",
                                        IdProfile = SelectedRecordId

                                    };

                                    newKesalahanRecords.Add(datangLewatRecord);
                                }
                                // If violation > 120, keep as "Ponteng Separuh Hari (TimeIn)" with existing IdSemakan and Exclude
                            }
                            else
                            {
                                // Actual time is better than expected, keep IdSemakan and set Exclude = True
                                kesalahan.IdSemakan = semakan.IdSemakan;
                                kesalahan.Exclude = true;
                            }
                        }

                        // CHECK FOR PONTENG SEPARUH HARI (TIMEOUT) VIOLATIONS
                        if (kesalahan.JenisKesalahan == "Ponteng Separuh Hari (TimeOut)" &&
                            semakan.ACTValOutNEW.HasValue && semakan.valOutNEW.HasValue)
                        {
                            if (semakan.ACTValOutNEW.Value < semakan.valOutNEW.Value)
                            {
                                var violation = semakan.valOutNEW.Value - semakan.ACTValOutNEW.Value;

                                if (violation <= 120) // 2 hours or less
                                {
                                    // Keep the original record but update it
                                    kesalahan.IdSemakan = semakan.IdSemakan; // Keep IdSemakan
                                    kesalahan.Exclude = true; // Set Exclude = True

                                    // Create new "Balik Awal" record
                                    var balikAwalRecord = new tbl_ATTKesalahan
                                    {
                                        IdStaff = kesalahan.IdStaff,
                                        Name = kesalahan.Name,
                                        Trk = kesalahan.Trk,
                                        JenisKesalahan = "Balik Awal",
                                        Exclude = null, // New violation record
                                        IdSemakan = null, // No semakan link for new violation
                                        Syrt = kesalahan.Syrt ?? "",
                                        Jab = kesalahan.Jab ?? "",
                                        Bhgn = kesalahan.Bhgn ?? "",
                                        Jaw = kesalahan.Jaw ?? "",
                                        IdProfile = SelectedRecordId
                                    };

                                    newKesalahanRecords.Add(balikAwalRecord);
                                }
                                // If violation > 120, keep as "Ponteng Separuh Hari (TimeOut)" with existing IdSemakan and Exclude
                            }
                            else
                            {
                                // Actual time is better than expected, keep IdSemakan and set Exclude = True
                                kesalahan.IdSemakan = semakan.IdSemakan;
                                kesalahan.Exclude = true;
                            }
                        }

                        // Update the original record
                        _context.tbl_ATTKesalahan.Update(kesalahan);

                        // Add new kesalahan records if any
                        if (newKesalahanRecords.Any())
                        {
                            _context.tbl_ATTKesalahan.AddRange(newKesalahanRecords);
                        }

                        await _context.SaveChangesAsync();
                    }

                    await transaction.CommitAsync();

                    //=== BUILD MESSAGE ===
                    var messageParts = new List<string>();
                    if (insertedCutiCount > 0)
                        messageParts.Add($"Cuti Umum: {insertedCutiCount} inserted");
                    if (insertedBorangACount > 0)
                        messageParts.Add($"Borang A: {insertedBorangACount} inserted");
                    if (insertedBorangCCount > 0)
                        messageParts.Add($"Borang C: {insertedBorangCCount} inserted");
                    if (insertedCutiSkokrafCount > 0)
                        messageParts.Add($"Cuti Skokraf: {insertedCutiSkokrafCount} inserted");
                    if (insertedTugasanCount > 0)
                        messageParts.Add($"Borang Tugasan: {insertedTugasanCount} inserted");
                    if (updatedCount > 0)
                        messageParts.Add($"{updatedCount} records updated");

                    TempData["Message"] = messageParts.Any() ? string.Join(". ", messageParts) + "." : "No new records to process.";
                    TempData["ActiveTab"] = activeTab;
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    TempData["Error"] = $"Error occurred during combined processing: {ex.Message}";
                    TempData["ActiveTab"] = activeTab;
                }
            }

            //TempData["FromProsesSemakan"] = true;
            return RedirectToAction("Search", "AttKesalahan", new
            {
                searchIdStaff = searchIdStaff,
                searchNama = searchNama,
                dateFrom = dateFrom?.ToString("yyyy-MM-dd"),
                dateTo = dateTo?.ToString("yyyy-MM-dd"),
                activeTab = activeTab,
                SelectedUserIds = SelectedUserIds,
                UpdatedBy = loggedInUsername,
                id = SelectedRecordId,
                skipDeletion = true  // Skip deletion when coming from ProcessSemakan
            });
        }
    }

}

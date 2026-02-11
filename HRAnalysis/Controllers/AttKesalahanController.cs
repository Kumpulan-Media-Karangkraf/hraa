using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HRAnalysis.Models;
using HRAnalysis.Models.ViewModel;
using System.Globalization;
using HRAnalysis.Data;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Caching.Memory;
using NuGet.Packaging;

namespace HRAnalysis.Controllers
{
    public class AttKesalahanController : Controller
    {
        private readonly AppDbContext _context;
        private readonly IMemoryCache _cache;
        private readonly ILogger<AttKesalahanController> _logger;

        public AttKesalahanController(AppDbContext context, IMemoryCache cache, ILogger<AttKesalahanController> logger)
        {
            _context = context;
            _cache = cache;
            _logger = logger;
        }

        public async Task<IActionResult> Search(string searchIdStaff = "", string searchNama = "", string searchSyrt = "", string searchJab = "", string searchBhgn = "", string searchJaw = "", string dateFrom = "", string dateTo = "", string activeTab = "attendance", string searchSelectedNama = "", List<string> SelectedUserIds = null, int? id = null)
        {
            var model = new AttKesalahanSearchViewModel();
            //profile id
            model.SelectedRecordId = id;
            ViewBag.PassedId = id;

            // Assign search parameters to the model
            model.SearchIdStaff = searchIdStaff;
            model.SearchNama = searchNama;
            model.SearchSyrt = searchSyrt;
            model.SearchJab = searchJab;
            model.SearchBhgn = searchBhgn;
            model.SearchJaw = searchJaw;
            model.SearchSelectedNama = searchSelectedNama;
            model.SelectedUserIds = SelectedUserIds ?? new List<string>();

            if (DateTime.TryParse(dateFrom, out DateTime parsedDateFrom))
                model.DateFrom = parsedDateFrom;
            if (DateTime.TryParse(dateTo, out DateTime parsedDateTo))
                model.DateTo = parsedDateTo;

            // Check if this is a search request
            bool isSearchRequest = !string.IsNullOrEmpty(searchIdStaff) || !string.IsNullOrEmpty(searchNama) ||
                !string.IsNullOrEmpty(searchSyrt) || !string.IsNullOrEmpty(searchJab) ||
                !string.IsNullOrEmpty(searchBhgn) || !string.IsNullOrEmpty(searchJaw) ||
                !string.IsNullOrEmpty(dateFrom) || !string.IsNullOrEmpty(dateTo) ||
                !string.IsNullOrEmpty(searchSelectedNama) ||
                (SelectedUserIds != null && SelectedUserIds.Any());

            // Delete non-matching records from BOTH tables based on search criteria
            if (isSearchRequest && id.HasValue)
            {
                // Build server-side query for records to DELETE (those that DON'T match criteria)
                var kesalahanDeleteQuery = _context.tbl_ATTKesalahan
                    .Where(x => x.IdProfile == id.Value);

                // Keep records matching ALL criteria; delete the rest
                if (!string.IsNullOrEmpty(searchIdStaff))
                    kesalahanDeleteQuery = kesalahanDeleteQuery.Where(x => x.IdStaff == null || !x.IdStaff.Contains(searchIdStaff));
                else if (!string.IsNullOrEmpty(searchNama))
                    kesalahanDeleteQuery = kesalahanDeleteQuery.Where(x => x.Name == null || !x.Name.Contains(searchNama));
                else if (model.DateFrom.HasValue)
                    kesalahanDeleteQuery = kesalahanDeleteQuery.Where(x => x.Trk < model.DateFrom.Value);
                else if (model.DateTo.HasValue)
                    kesalahanDeleteQuery = kesalahanDeleteQuery.Where(x => x.Trk > model.DateTo.Value);

                var kesalahanRecordsToDelete = await kesalahanDeleteQuery.ToListAsync();

                // Same for tbl_ATTSemakanV1
                var semakanDeleteQuery = _context.tbl_ATTSemakanV1
                    .Where(x => x.IdProfile == id.Value);

                if (!string.IsNullOrEmpty(searchIdStaff))
                    semakanDeleteQuery = semakanDeleteQuery.Where(x => x.IdStaff == null || !x.IdStaff.Contains(searchIdStaff));
                else if (!string.IsNullOrEmpty(searchNama))
                    semakanDeleteQuery = semakanDeleteQuery.Where(x => x.Name == null || !x.Name.Contains(searchNama));
                else if (model.DateFrom.HasValue)
                    semakanDeleteQuery = semakanDeleteQuery.Where(x => x.Trk < model.DateFrom.Value);
                else if (model.DateTo.HasValue)
                    semakanDeleteQuery = semakanDeleteQuery.Where(x => x.Trk > model.DateTo.Value);

                var semakanRecordsToDelete = await semakanDeleteQuery.ToListAsync();

                if (kesalahanRecordsToDelete.Any())
                    _context.tbl_ATTKesalahan.RemoveRange(kesalahanRecordsToDelete);

                if (semakanRecordsToDelete.Any())
                    _context.tbl_ATTSemakanV1.RemoveRange(semakanRecordsToDelete);

                if (kesalahanRecordsToDelete.Any() || semakanRecordsToDelete.Any())
                    await _context.SaveChangesAsync();
            }

            // Load existing records (after deletion) if Profile ID exists
            if (id.HasValue)
            {
                var existingRecords = await _context.tbl_ATTKesalahan
                    .Where(x => x.IdProfile == id.Value)
                    .OrderByDescending(x => x.Trk)
                    .ToListAsync();

                model.ExistingKesalahanRecords = existingRecords;
                ViewBag.HasExistingRecords = existingRecords.Any();

                // Check semakan access
                var loggedInUsername = HttpContext.Session.GetString("Username");
                bool userHasSemakanAccess = false;
                if (!string.IsNullOrEmpty(loggedInUsername))
                {
                    userHasSemakanAccess = _context.tbl_ATTSemakanV1
                        .Any(x => x.UpdatedBy == loggedInUsername && x.IdProfile == id.Value);
                }
                ViewBag.ShowSemakanColumns = userHasSemakanAccess;
            }
            else
            {
                ViewBag.HasExistingRecords = false;
            }

            if (isSearchRequest)
            {
                return await Search(model);
            }

            // Add ALL ViewBag assignments including NamaList
            ViewBag.SyrtList = GetSyrtList();
            ViewBag.JabList = GetJabList();
            ViewBag.BhgnList = GetBhgnList();
            ViewBag.JawList = GetJawList();
            ViewBag.NamaList = GetNamaList();
            ViewBag.ActiveTab = activeTab;
            ViewBag.Searched = isSearchRequest;

            return View(model);
        }

        [HttpPost]
        public async Task<IActionResult> Search(AttKesalahanSearchViewModel model)
        {
            var loggedInUsername = HttpContext.Session.GetString("Username");

            bool userHasSemakanAccess = false;

            if (model.SelectedRecordId.HasValue && !string.IsNullOrEmpty(loggedInUsername))
            {
                userHasSemakanAccess = await _context.tbl_ATTSemakanV1
                    .AnyAsync(x => x.UpdatedBy == loggedInUsername && x.IdProfile == model.SelectedRecordId.Value);
            }

            // Pass to view
            ViewBag.ShowSemakanColumns = userHasSemakanAccess;

            var query = _context.v_HRA_AttKesalahan.AsQueryable();

            // Apply filters
            if (!string.IsNullOrEmpty(model.SearchIdStaff))
            {
                query = query.Where(x => x.idstaff != null && x.idstaff.Contains(model.SearchIdStaff));
            }

            if (!string.IsNullOrEmpty(model.SearchNama))
            {
                query = query.Where(x => x.Nama != null && x.Nama.Contains(model.SearchNama));
            }

            // IMPORTANT: Multi-select user filter - this takes priority over single name search
            if (model.SelectedUserIds != null && model.SelectedUserIds.Any())
            {
                // Filter by multiple selected user IDs
                query = query.Where(x => x.idstaff != null && model.SelectedUserIds.Contains(x.idstaff));
            }
            else if (!string.IsNullOrEmpty(model.SearchSelectedNama))
            {
                // Fallback to single name selection if no multi-select
                query = query.Where(x => x.idstaff != null && x.idstaff == model.SearchSelectedNama);
            }

            if (!string.IsNullOrEmpty(model.SearchSyrt))
            {
                query = query.Where(x => x.Syrt != null && x.Syrt.Contains(model.SearchSyrt));
            }

            if (!string.IsNullOrEmpty(model.SearchJab))
            {
                query = query.Where(x => x.Jab != null && x.Jab.Contains(model.SearchJab));
            }

            if (!string.IsNullOrEmpty(model.SearchBhgn))
            {
                query = query.Where(x => x.Bhgn != null && x.Bhgn.Contains(model.SearchBhgn));
            }

            if (!string.IsNullOrEmpty(model.SearchJaw))
            {
                query = query.Where(x => x.Jaw != null && x.Jaw.Contains(model.SearchJaw));
            }

            if (model.DateFrom.HasValue)
            {
                query = query.Where(x => x.Tarikh.Date >= model.DateFrom.Value.Date);
            }

            if (model.DateTo.HasValue)
            {
                query = query.Where(x => x.Tarikh.Date <= model.DateTo.Value.Date);
            }

            var rawResults = await query.OrderBy(x => x.Tarikh).ToListAsync();

            // Process results and determine JenisKesalahan
            model.SearchResults = rawResults
                .SelectMany(x => ProcessAttendanceRecord(x)) // 🔥 Use SelectMany to flatten the list
                .Where(x => x.HasProblem)
                .ToList();

            // Reuse rawResults for ViewRecords (same data, different sort order)
            model.ViewRecords = rawResults.OrderByDescending(x => x.Tarikh).ToList();

            // IMPROVED Auto transfer logic with IdProfile-focused duplicate handling
            if (model.SearchResults.Any())
            {
                var transferredCount = 0;
                var updatedCount = 0;

                // Filter out "Hari Tidak Bekerja" records
                var recordsToProcess = model.SearchResults
                    .Where(x => x.JenisKesalahan != "Hari Tidak Bekerja")
                    .ToList();

                if (recordsToProcess.Any())
                {
                    // Get all existing records in one query for better performance
                    var staffIds = recordsToProcess.Select(x => x.idstaff).Distinct().ToList();
                    var dateRange = recordsToProcess.Select(x => x.Tarikh.Date).Distinct().ToList();

                    var existingRecords = await _context.tbl_ATTKesalahan
                        .Where(x => x.IdStaff != null &&
                                   staffIds.Contains(x.IdStaff) &&
                                   dateRange.Contains(x.Trk.Date))
                        .ToListAsync();

                    // ✅ FIXED: Create a lookup that checks BOTH general records AND profile-specific records
                    var existingLookup = existingRecords
                        .GroupBy(x => new { x.IdStaff, Date = x.Trk.Date, x.JenisKesalahan })
                        .ToDictionary(g => g.Key, g => g.ToList()); // Keep all records, not just first

                    // Process records in smaller batches to avoid transaction log issues
                    const int batchSize = 100;
                    var batches = recordsToProcess
                        .Select((item, index) => new { item, index })
                        .GroupBy(x => x.index / batchSize)
                        .Select(g => g.Select(x => x.item).ToList())
                        .ToList();

                    foreach (var batch in batches)
                    {
                        using var transaction = await _context.Database.BeginTransactionAsync();
                        try
                        {
                            foreach (var result in batch)
                            {
                                var originalRecord = rawResults.FirstOrDefault(x =>
                                    x.idstaff == result.idstaff &&
                                    x.Tarikh == result.Tarikh);

                                if (originalRecord != null)
                                {
                                    // ✅ FIXED: Create lookup key WITHOUT IdProfile first
                                    var generalLookupKey = new
                                    {
                                        IdStaff = originalRecord.idstaff,
                                        Date = originalRecord.Tarikh.Date,
                                        JenisKesalahan = result.JenisKesalahan ?? ""
                                    };

                                    // Check if ANY record exists for this staff/date/error type
                                    if (existingLookup.TryGetValue(generalLookupKey, out var existingRecordsList))
                                    {
                                        // Check if there's a record with the SAME IdProfile
                                        var profileSpecificRecord = existingRecordsList
                                            .FirstOrDefault(x => x.IdProfile == model.SelectedRecordId);

                                        if (profileSpecificRecord != null)
                                        {
                                            // ✅ EXACT MATCH with same IdProfile — UPDATE existing record
                                            profileSpecificRecord.Name = originalRecord.Nama ?? "";
                                            profileSpecificRecord.Trk = originalRecord.Tarikh;
                                            profileSpecificRecord.Syrt = originalRecord.Syrt ?? "";
                                            profileSpecificRecord.Jab = originalRecord.Jab ?? "";
                                            profileSpecificRecord.Bhgn = originalRecord.Bhgn ?? "";
                                            profileSpecificRecord.Jaw = originalRecord.Jaw ?? "";

                                            _context.tbl_ATTKesalahan.Update(profileSpecificRecord);
                                            updatedCount++;


                                        }
                                        else
                                        {
                                            // ✅ SAME staff/date/error EXISTS but with DIFFERENT IdProfile — CREATE NEW
                                            var kesalahan = new tbl_ATTKesalahan
                                            {
                                                IdStaff = originalRecord.idstaff ?? "",
                                                Name = originalRecord.Nama ?? "",
                                                Trk = originalRecord.Tarikh,
                                                JenisKesalahan = result.JenisKesalahan ?? "",
                                                Syrt = originalRecord.Syrt ?? "",
                                                Jab = originalRecord.Jab ?? "",
                                                Bhgn = originalRecord.Bhgn ?? "",
                                                Jaw = originalRecord.Jaw ?? "",
                                                IdProfile = model.SelectedRecordId
                                            };

                                            _context.tbl_ATTKesalahan.Add(kesalahan);
                                            transferredCount++;

                                        }
                                    }
                                    else
                                    {
                                        // ✅ NO record exists for this staff/date/error — CREATE NEW
                                        var kesalahan = new tbl_ATTKesalahan
                                        {
                                            IdStaff = originalRecord.idstaff ?? "",
                                            Name = originalRecord.Nama ?? "",
                                            Trk = originalRecord.Tarikh,
                                            JenisKesalahan = result.JenisKesalahan ?? "",
                                            Syrt = originalRecord.Syrt ?? "",
                                            Jab = originalRecord.Jab ?? "",
                                            Bhgn = originalRecord.Bhgn ?? "",
                                            Jaw = originalRecord.Jaw ?? "",
                                            IdProfile = model.SelectedRecordId
                                        };

                                        // 🆕 Check if identical key already exists in batch (prevent EF crash)
                                        int duplicateCount = existingLookup.ContainsKey(generalLookupKey)
                                            ? existingLookup[generalLookupKey].Count
                                            : 0;

                                        if (duplicateCount > 0)
                                        {
                                            kesalahan.JenisKesalahan += $" #{duplicateCount + 1}";
                                        }

                                        _context.tbl_ATTKesalahan.Add(kesalahan);
                                        transferredCount++;

                                        // 🆕 Update the in-memory lookup
                                        if (!existingLookup.ContainsKey(generalLookupKey))
                                            existingLookup[generalLookupKey] = new List<tbl_ATTKesalahan>();

                                        existingLookup[generalLookupKey].Add(kesalahan);
                                    }
                                }
                            } // ← closing `foreach (var result in batch)`

                            await _context.SaveChangesAsync();
                            await transaction.CommitAsync();
                        }
                        catch (Exception ex)
                        {
                            await transaction.RollbackAsync();
                            TempData["ErrorMessage"] = $"Error processing batch: {ex.Message}";
                            break;
                        }
                    } // ← closing `foreach (var batch in batches)`

                    // Set success message
                    if (transferredCount > 0 || updatedCount > 0)
                    {
                        var message = "";
                        if (transferredCount > 0 && updatedCount > 0)
                        {
                            message = $"Secara automatik memindahkan {transferredCount} rekod baharu dan mengemas kini {updatedCount} rekod sedia ada ke dalam pangkalan data.";
                        }
                        else if (transferredCount > 0)
                        {
                            message = $"Secara automatik memindahkan {transferredCount} rekod baharu ke dalam pangkalan data.";
                        }
                        else if (updatedCount > 0)
                        {
                            message = $"Secara automatik mengemas kini {updatedCount} rekod sedia ada dalam pangkalan data.";
                        }

                        TempData["SuccessMessage"] = message;
                    }
                }
            }

            // ✅ MAIN CHANGE: Filter tbl_ATTKesalahan records by IdProfile
            var kesalahanQuery = _context.tbl_ATTKesalahan.AsQueryable();

            // 🔥 CRITICAL: Filter by IdProfile first if it exists
            if (model.SelectedRecordId.HasValue)
            {
                kesalahanQuery = kesalahanQuery.Where(x => x.IdProfile == model.SelectedRecordId.Value);
            }

            // Apply additional search filters
            if (!string.IsNullOrEmpty(model.SearchIdStaff))
            {
                kesalahanQuery = kesalahanQuery.Where(x => x.IdStaff != null && x.IdStaff.Contains(model.SearchIdStaff));
            }

            if (!string.IsNullOrEmpty(model.SearchNama))
            {
                kesalahanQuery = kesalahanQuery.Where(x => x.Name != null && x.Name.Contains(model.SearchNama));
            }

            // Apply multi-select filter to kesalahan query
            if (model.SelectedUserIds != null && model.SelectedUserIds.Any())
            {
                kesalahanQuery = kesalahanQuery.Where(x => model.SelectedUserIds.Contains(x.IdStaff));
            }
            else if (!string.IsNullOrEmpty(model.SearchSelectedNama))
            {
                kesalahanQuery = kesalahanQuery.Where(x => x.IdStaff == model.SearchSelectedNama);
            }

            if (!string.IsNullOrEmpty(model.SearchSyrt))
            {
                kesalahanQuery = kesalahanQuery.Where(x => x.Syrt != null && x.Syrt.Contains(model.SearchSyrt));
            }

            if (!string.IsNullOrEmpty(model.SearchJab))
            {
                kesalahanQuery = kesalahanQuery.Where(x => x.Jab != null && x.Jab.Contains(model.SearchJab));
            }

            if (!string.IsNullOrEmpty(model.SearchBhgn))
            {
                kesalahanQuery = kesalahanQuery.Where(x => x.Bhgn != null && x.Bhgn.Contains(model.SearchBhgn));
            }

            if (!string.IsNullOrEmpty(model.SearchJaw))
            {
                kesalahanQuery = kesalahanQuery.Where(x => x.Jaw != null && x.Jaw.Contains(model.SearchJaw));
            }

            if (model.DateFrom.HasValue)
            {
                kesalahanQuery = kesalahanQuery.Where(x => x.Trk.Date >= model.DateFrom.Value.Date);
            }

            if (model.DateTo.HasValue)
            {
                kesalahanQuery = kesalahanQuery.Where(x => x.Trk.Date <= model.DateTo.Value.Date);
            }

            model.KesalahanRecords = await kesalahanQuery
                .Where(x => x.JenisKesalahan != "Hari Tidak Bekerja")
                .OrderByDescending(x => x.Trk)
                .ToListAsync();

            // Populate ALL dropdown lists for the view INCLUDING NamaList
            ViewBag.SyrtList = GetSyrtList();
            ViewBag.JabList = GetJabList();
            ViewBag.BhgnList = GetBhgnList();
            ViewBag.JawList = GetJawList();
            ViewBag.NamaList = GetNamaList();
            ViewBag.Searched = true;

            return View(model);
        }

        public JsonResult GetStaffById(string idStaff)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(idStaff))
                {
                    return Json(new { success = false, message = "ID Staf tidak boleh kosong" });
                }

                // Query to find staff by ID
                var staff = _context.v_HRA_AttKesalahan
                    .Where(x => x.idstaff == idStaff.Trim())
                    .FirstOrDefault();

                if (staff == null)
                {
                    return Json(new { success = false, message = "ID Staf tidak dijumpai dalam sistem" });
                }

                return Json(new
                {
                    success = true,
                    staff = new
                    {
                        idstaff = staff.idstaff,
                        nama = staff.Nama,
                        syarikat = staff.Syrt,
                        jabatan = staff.Jab,
                        bahagian = staff.Bhgn
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetStaffById for idStaff={IdStaff}", idStaff);
                return Json(new { success = false, message = "Ralat sistem semasa mencari data staf" });
            }
        }

        // Enhanced GetFilteredData method (your existing method with slight improvements)
        public JsonResult GetFilteredData(string syarikat, string jabatan, string bahagian)
        {
            try
            {
                var query = _context.v_HRA_AttKesalahan.AsQueryable();

                // Apply filters
                if (!string.IsNullOrEmpty(syarikat))
                    query = query.Where(x => x.Syrt == syarikat);
                if (!string.IsNullOrEmpty(jabatan))
                    query = query.Where(x => x.Jab == jabatan);
                if (!string.IsNullOrEmpty(bahagian))
                    query = query.Where(x => x.Bhgn == bahagian);

                // Syarikat List
                var syarikatList = query
                    .Where(x => !string.IsNullOrEmpty(x.Syrt))
                    .GroupBy(x => x.Syrt)
                    .Select(g => new SelectListItem { Value = g.Key, Text = g.Key })
                    .OrderBy(x => x.Text)
                    .ToList();

                // Jabatan List
                var jabatanList = query
                    .Where(x => !string.IsNullOrEmpty(x.Jab))
                    .GroupBy(x => x.Jab)
                    .Select(g => new SelectListItem { Value = g.Key, Text = g.Key })
                    .OrderBy(x => x.Text)
                    .ToList();

                // Bahagian List
                var bahagianList = query
                    .Where(x => !string.IsNullOrEmpty(x.Bhgn))
                    .GroupBy(x => x.Bhgn)
                    .Select(g => new SelectListItem { Value = g.Key, Text = g.Key })
                    .OrderBy(x => x.Text)
                    .ToList();

                // Nama List
                var namaList = query
                    .Where(x => !string.IsNullOrEmpty(x.Nama) && !string.IsNullOrEmpty(x.idstaff))
                    .GroupBy(x => new { x.idstaff, x.Nama })
                    .Select(g => new SelectListItem { Value = g.Key.idstaff, Text = g.Key.Nama })
                    .OrderBy(x => x.Text)
                    .ToList();

                return Json(new
                {
                    syarikatList,
                    jabatanList,
                    bahagianList,
                    namaList
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetFilteredData");
                return Json(new
                {
                    syarikatList = new List<SelectListItem>(),
                    jabatanList = new List<SelectListItem>(),
                    bahagianList = new List<SelectListItem>(),
                    namaList = new List<SelectListItem>()
                });
            }
        }

        private List<SelectListItem> GetNamaList()
        {
            return _cache.GetOrCreate("dropdown_nama", entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = CacheDuration;
                var list = _context.v_HRA_AttKesalahan
                    .Where(x => !string.IsNullOrEmpty(x.Nama))
                    .GroupBy(x => new { x.idstaff, x.Nama })
                    .Select(g => new SelectListItem { Value = g.Key.idstaff, Text = g.Key.Nama })
                    .OrderBy(x => x.Text)
                    .ToList();
                list.Insert(0, new SelectListItem { Value = "", Text = "-- Pilih Nama Staf --" });
                return list;
            })!;
        }

        [HttpPost]
        public async Task<JsonResult> GetUsersByFilters(string syrt = "", string jab = "", string bhgn = "", string jaw = "", string searchUser = "")
        {
            var query = _context.v_HRA_AttKesalahan.AsQueryable();

            // Apply filters
            if (!string.IsNullOrEmpty(syrt))
            {
                query = query.Where(x => x.Syrt != null && x.Syrt.Contains(syrt));
            }

            if (!string.IsNullOrEmpty(jab))
            {
                query = query.Where(x => x.Jab != null && x.Jab.Contains(jab));
            }

            if (!string.IsNullOrEmpty(bhgn))
            {
                query = query.Where(x => x.Bhgn != null && x.Bhgn.Contains(bhgn));
            }

            if (!string.IsNullOrEmpty(jaw))
            {
                query = query.Where(x => x.Jaw != null && x.Jaw.Contains(jaw));
            }

            if (!string.IsNullOrEmpty(searchUser))
            {
                query = query.Where(x =>
                    (x.idstaff != null && x.idstaff.Contains(searchUser)) ||
                    (x.Nama != null && x.Nama.Contains(searchUser))
                );
            }

            var users = await query
                .Where(x => !string.IsNullOrEmpty(x.idstaff) && !string.IsNullOrEmpty(x.Nama))
                .Select(x => new { x.idstaff, x.Nama, x.Syrt, x.Jab, x.Bhgn, x.Jaw })
                .Distinct()
                .OrderBy(x => x.Nama)
                .ToListAsync();

            var userList = users.Select(x => new
            {
                IdStaff = x.idstaff,
                Name = x.Nama,
                Syrt = x.Syrt,
                Jab = x.Jab,
                Bhgn = x.Bhgn,
                Jaw = x.Jaw,
                DisplayText = $"{x.idstaff} - {x.Nama}"
            }).ToList();

            return Json(userList);
        }


        private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);

        private List<SelectListItem> GetSyrtList()
        {
            return _cache.GetOrCreate("dropdown_syrt", entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = CacheDuration;
                var list = _context.v_HRA_AttKesalahan
                    .Where(x => !string.IsNullOrEmpty(x.Syrt))
                    .Select(x => x.Syrt).Distinct().OrderBy(x => x)
                    .Select(x => new SelectListItem { Value = x, Text = x })
                    .ToList();
                list.Insert(0, new SelectListItem { Value = "", Text = "-- Pilih Syarikat --" });
                return list;
            })!;
        }

        private List<SelectListItem> GetJabList()
        {
            return _cache.GetOrCreate("dropdown_jab", entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = CacheDuration;
                var list = _context.v_HRA_AttKesalahan
                    .Where(x => !string.IsNullOrEmpty(x.Jab))
                    .Select(x => x.Jab).Distinct().OrderBy(x => x)
                    .Select(x => new SelectListItem { Value = x, Text = x })
                    .ToList();
                list.Insert(0, new SelectListItem { Value = "", Text = "-- Pilih Jabatan --" });
                return list;
            })!;
        }

        private List<SelectListItem> GetBhgnList()
        {
            return _cache.GetOrCreate("dropdown_bhgn", entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = CacheDuration;
                var list = _context.v_HRA_AttKesalahan
                    .Where(x => !string.IsNullOrEmpty(x.Bhgn))
                    .Select(x => x.Bhgn).Distinct().OrderBy(x => x)
                    .Select(x => new SelectListItem { Value = x, Text = x })
                    .ToList();
                list.Insert(0, new SelectListItem { Value = "", Text = "-- Pilih Bahagian --" });
                return list;
            })!;
        }

        private List<SelectListItem> GetJawList()
        {
            return _cache.GetOrCreate("dropdown_jaw", entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = CacheDuration;
                var list = _context.v_HRA_AttKesalahan
                    .Where(x => !string.IsNullOrEmpty(x.Jaw))
                    .Select(x => x.Jaw).Distinct().OrderBy(x => x)
                    .Select(x => new SelectListItem { Value = x, Text = x })
                    .ToList();
                list.Insert(0, new SelectListItem { Value = "", Text = "-- Pilih Jawatan --" });
                return list;
            })!;
        }



        private List<AttKesalahanResultViewModel> ProcessAttendanceRecord(v_HRA_AttKesalahan record, int? selectedRecordId = null)
        {
            var results = new List<AttKesalahanResultViewModel>();

            var shiftType = DetermineShiftTypeFromRoster(record);
            var issues = CheckRosterBasedTimeIssues(record); // This can return multiple issues

            if (issues == null || !issues.Any())
                return results; // No issues

            foreach (var issue in issues)
            {
                var result = new AttKesalahanResultViewModel
                {
                    idstaff = record.idstaff,
                    Nama = record.Nama,
                    Tarikh = record.Tarikh,
                    TimeIn = record.TimeIn,
                    TimeOut = record.TimeOut,
                    StatusIn = record.StatusIn,
                    StatusOut = record.StatusOut,
                    ShiftType = shiftType,
                    JenisKesalahan = issue,
                    HasProblem = true,
                    SelectedRecordId = selectedRecordId
                };

                results.Add(result);
            }

            return results;
        }


        private string DetermineShiftTypeFromRoster(v_HRA_AttKesalahan record)
        {
            // If no roster times available, try to determine from actual TimeIn
            if (!record.Roster_TImeIn.HasValue)
            {
                if (record.TimeIn.HasValue)
                {
                    var time = record.TimeIn.Value.TimeOfDay;
                    return (time >= TimeSpan.FromHours(6) && time < TimeSpan.FromHours(20)) ? "Morning" : "Night";
                }
                return "Unknown";
            }

            var rosterTimeIn = record.Roster_TImeIn.Value.TimeOfDay;

            // Determine shift type based on roster start time
            if (rosterTimeIn >= TimeSpan.FromHours(6) && rosterTimeIn < TimeSpan.FromHours(20))
            {
                return "Morning";
            }
            else if (rosterTimeIn >= TimeSpan.FromHours(20) || rosterTimeIn < TimeSpan.FromHours(6))
            {
                return "Night";
            }
            else
            {
                return "Unknown";
            }
        }

        private string DetermineJenisKesalahanWithRoster(v_HRA_AttKesalahan record, string shiftType)
        {
            // Debug logging


            // ✅ CHECK FOR WEEKENDS FIRST - Check roster times for 00:00 AM
            if (record.Roster_TImeIn.HasValue && record.Roster_Timeout.HasValue)
            {
                var rosterTimeInTime = record.Roster_TImeIn.Value.TimeOfDay;
                var rosterTimeOutTime = record.Roster_Timeout.Value.TimeOfDay;

                // Check if both roster times are 00:00 AM (midnight)
                if (rosterTimeInTime == TimeSpan.Zero && rosterTimeOutTime == TimeSpan.Zero)
                {
                    var dayOfWeek = record.Tarikh.DayOfWeek;
                    return "Hari Tidak Bekerja";
                }
            }

            // Check for both StatusIn and StatusOut being "N" (NEW)
            if (record.StatusIn == "N" && record.StatusOut == "N")
            {
                return "Ponteng";
            }

            // Check for null TimeIn or TimeOut (highest priority after weekends)
            if (record.TimeIn == null && record.TimeOut == null)
            {
                return "Ponteng";
            }

            if (record.TimeIn == null)
            {
                return "Tiada TimeIn";
            }

            if (record.TimeOut == null)
            {
                return "Tiada TimeOut";
            }

            // If both StatusIn and StatusOut are "Y", check time-based issues against roster
            if (record.StatusIn == "Y" && record.StatusOut == "Y")
            {
                // Check if there are roster-based time issues
                var rosterIssues = CheckRosterBasedTimeIssues(record);
                if (rosterIssues.Any())
                {
                    // Return first issue for display, but all issues will be handled in transfer
                    return rosterIssues.First();
                }

                return "OK";
            }

            // Check for null status issues
            if (string.IsNullOrEmpty(record.StatusIn) && !string.IsNullOrEmpty(record.StatusOut))
            {
                return "Masalah StatusIn";
            }

            if (string.IsNullOrEmpty(record.StatusOut) && !string.IsNullOrEmpty(record.StatusIn))
            {
                return "Masalah StatusOut";
            }

            // Check roster-based time issues for status problems
            var timeIssues = CheckRosterBasedTimeIssues(record);
            if (timeIssues.Any())
            {
                return timeIssues.First();
            }

            // Check individual status issues
            if (record.StatusIn == "N" && record.StatusOut != "N")
            {
                return "StatusIn";
            }

            if (record.StatusOut == "N" && record.StatusIn != "N")
            {
                return "StatusOut";
            }

            return "Unknown Issue";
        }

        [HttpPost]
        public async Task<IActionResult> TransferToKesalahan(AttKesalahanSearchViewModel model)
        {
            var loggedInUsername = HttpContext.Session.GetString("Username");
            if (model.SelectedItems != null && model.SelectedItems.Any())
            {
                var updatedCount = 0;
                var createdCount = 0;
                var skippedCount = 0;
                var notFoundCount = 0;
                var errorDetails = new List<string>();

                // Extract selected user IDs from SelectedItems for multi-user validation
                var selectedUserIds = new HashSet<string>();
                foreach (var selectedItem in model.SelectedItems)
                {
                    var parts = selectedItem.Split('_');
                    if (parts.Length >= 2)
                    {
                        selectedUserIds.Add(parts[0]);
                    }
                }


                foreach (var selectedItem in model.SelectedItems)
                {

                    var parts = selectedItem.Split('_');
                    if (parts.Length >= 2)
                    {
                        var idStaff = parts[0];

                        // ✅ FIXED: More flexible date parsing
                        DateTime tarikh;
                        bool dateParseSuccess = false;

                        if (DateTime.TryParseExact(parts[1], "yyyyMMddHHmmss", null, DateTimeStyles.None, out tarikh))
                        {
                            dateParseSuccess = true;
                        }
                        else if (DateTime.TryParseExact(parts[1], "yyyyMMdd", null, DateTimeStyles.None, out tarikh))
                        {
                            dateParseSuccess = true;
                        }
                        else if (DateTime.TryParse(parts[1], out tarikh))
                        {
                            dateParseSuccess = true;
                        }

                        if (!dateParseSuccess)
                        {
                            errorDetails.Add($"Cannot parse date for {idStaff}: {parts[1]}");
                            continue;
                        }


                        // ✅ FIXED: More flexible record finding - try exact match first, then date-only match
                        var originalRecord = await _context.v_HRA_AttKesalahan
                            .FirstOrDefaultAsync(x => x.idstaff == idStaff &&
                                               x.Tarikh.Year == tarikh.Year &&
                                               x.Tarikh.Month == tarikh.Month &&
                                               x.Tarikh.Day == tarikh.Day &&
                                               x.Tarikh.Hour == tarikh.Hour &&
                                               x.Tarikh.Minute == tarikh.Minute &&
                                               x.Tarikh.Second == tarikh.Second);

                        // If exact match not found, try date-only match
                        if (originalRecord == null)
                        {
                            originalRecord = await _context.v_HRA_AttKesalahan
                                .FirstOrDefaultAsync(x => x.idstaff == idStaff &&
                                                   x.Tarikh.Date == tarikh.Date);
                        }

                        if (originalRecord != null)
                        {

                            // ✅ SIMPLIFIED: Less strict filter validation
                            bool matchesFilter = true;
                            var filterReasons = new List<string>();

                            // Check basic filters
                            if (!string.IsNullOrEmpty(model.SearchSyrt) && originalRecord.Syrt != model.SearchSyrt)
                            {
                                matchesFilter = false;
                                filterReasons.Add($"Syarikat mismatch: {originalRecord.Syrt} != {model.SearchSyrt}");
                            }

                            if (!string.IsNullOrEmpty(model.SearchJab) && originalRecord.Jab != model.SearchJab)
                            {
                                matchesFilter = false;
                                filterReasons.Add($"Jabatan mismatch: {originalRecord.Jab} != {model.SearchJab}");
                            }

                            if (!string.IsNullOrEmpty(model.SearchBhgn) && originalRecord.Bhgn != model.SearchBhgn)
                            {
                                matchesFilter = false;
                                filterReasons.Add($"Bahagian mismatch: {originalRecord.Bhgn} != {model.SearchBhgn}");
                            }

                            if (!string.IsNullOrEmpty(model.SearchJaw) && originalRecord.Jaw != model.SearchJaw)
                            {
                                matchesFilter = false;
                                filterReasons.Add($"Jawatan mismatch: {originalRecord.Jaw} != {model.SearchJaw}");
                            }

                            // Date range validation
                            if (model.DateFrom.HasValue && originalRecord.Tarikh.Date < model.DateFrom.Value.Date)
                            {
                                matchesFilter = false;
                                filterReasons.Add($"Date before range: {originalRecord.Tarikh.Date} < {model.DateFrom.Value.Date}");
                            }

                            if (model.DateTo.HasValue && originalRecord.Tarikh.Date > model.DateTo.Value.Date)
                            {
                                matchesFilter = false;
                                filterReasons.Add($"Date after range: {originalRecord.Tarikh.Date} > {model.DateTo.Value.Date}");
                            }

                            if (!matchesFilter)
                            {
                                foreach (var reason in filterReasons)
                                {
                                }
                                skippedCount++;
                                continue;
                            }

                            // ✅ FIXED: Check for roster-based issues with better debugging
                            var rosterIssues = CheckRosterBasedTimeIssues(originalRecord);


                            // Filter out "OK" issues and get individual issue types
                            var validIssues = rosterIssues.Where(x => x != "OK" && !string.IsNullOrEmpty(x)).ToList();

                            if (!validIssues.Any())
                            {
                                skippedCount++;
                                continue;
                            }


                            // Process the transfer
                            using var transaction = await _context.Database.BeginTransactionAsync();
                            try
                            {
                                // Remove existing records for this staff and date first
                                var existingKesalahanRecords = await _context.tbl_ATTKesalahan
                                    .Where(x => x.IdStaff == originalRecord.idstaff &&
                                           x.Trk.Date == originalRecord.Tarikh.Date)
                                    .ToListAsync();

                                bool hadExistingRecords = existingKesalahanRecords.Any();

                                if (hadExistingRecords)
                                {
                                    _context.tbl_ATTKesalahan.RemoveRange(existingKesalahanRecords);
                                }

                                // Create separate records for each issue type
                                var recordsCreatedForThisStaff = 0;
                                foreach (var issue in validIssues)
                                {
                                    var newKesalahanRecord = new tbl_ATTKesalahan
                                    {
                                        IdStaff = originalRecord.idstaff,
                                        Name = originalRecord.Nama,
                                        Trk = originalRecord.Tarikh,
                                        JenisKesalahan = issue,
                                        Syrt = originalRecord.Syrt,
                                        Jab = originalRecord.Jab,
                                        Bhgn = originalRecord.Bhgn,
                                        Jaw = originalRecord.Jaw,
                                        IdProfile = model.SelectedRecordId
                                    };

                                    _context.tbl_ATTKesalahan.Add(newKesalahanRecord);
                                    createdCount++;
                                    recordsCreatedForThisStaff++;

                                }

                                // Save changes for each staff member individually
                                await _context.SaveChangesAsync();
                                await transaction.CommitAsync();

                                // Count as updated if had existing records
                                if (hadExistingRecords)
                                {
                                    updatedCount++;
                                }

                            }
                            catch (Exception ex)
                            {
                                await transaction.RollbackAsync();
                                errorDetails.Add($"Error processing {originalRecord.idstaff}: {ex.Message}");
                                continue;
                            }
                        }
                        else
                        {
                            errorDetails.Add($"Record not found: {idStaff} on {tarikh:yyyy-MM-dd}");
                            notFoundCount++;
                        }
                    }
                    else
                    {
                        errorDetails.Add($"Invalid format: {selectedItem}");
                    }
                }

                // Enhanced result messaging
                var selectedUserCount = selectedUserIds.Count;
                var message = "";

                if (createdCount > 0)
                {
                    message = $"Successfully created {createdCount} issue records for {selectedUserCount} selected user(s).";
                }

                if (updatedCount > 0)
                {
                    if (!string.IsNullOrEmpty(message)) message += " ";
                    message += $"Updated {updatedCount} staff records.";
                }

                if (createdCount == 0 && updatedCount == 0)
                {
                    message = $"No records were created or updated for {selectedUserCount} selected user(s).";
                }

                if (skippedCount > 0)
                {
                    message += $" {skippedCount} records were skipped.";
                }

                if (notFoundCount > 0)
                {
                    message += $" {notFoundCount} records were not found.";
                }

                // Add error details if any
                if (errorDetails.Any())
                {
                    message += $" Errors: {string.Join("; ", errorDetails)}";
                }


                if (createdCount > 0 || updatedCount > 0)
                {
                    TempData["SuccessMessage"] = message;
                }
                else
                {
                    TempData["ErrorMessage"] = message;
                }
            }
            else
            {
                TempData["ErrorMessage"] = "No items were selected for transfer.";
            }

            return RedirectToAction(nameof(Search));
        }

        private List<string> CheckRosterBasedTimeIssues(v_HRA_AttKesalahan record)
        {
            var issues = new List<string>();

            // Check for weekend roster first (00:00 AM times)
            if (record.Roster_TImeIn.HasValue && record.Roster_Timeout.HasValue)
            {
                var rosterTimeInTime = record.Roster_TImeIn.Value.TimeOfDay;
                var rosterTimeOutTime = record.Roster_Timeout.Value.TimeOfDay;

                if (rosterTimeInTime == TimeSpan.Zero && rosterTimeOutTime == TimeSpan.Zero)
                {
                    return issues;
                }
            }

            // Check for Ponteng when both StatusIn and StatusOut are "N" (MOVED UP)
            if (record.StatusIn == "N" && record.StatusOut == "N")
            {
                // Only consider it as Ponteng if there are missing times or missing roster
                bool hasMissingTimes = !record.TimeIn.HasValue || !record.TimeOut.HasValue;
                bool hasMissingRoster = !record.Roster_TImeIn.HasValue || !record.Roster_Timeout.HasValue;

                if (hasMissingTimes || hasMissingRoster)
                {
                    issues.Add("Ponteng");
                    return issues; // Return immediately since this is the primary issue
                }
                else
                {
                    // Continue with normal time-based issue checking
                }
            }

            // Skip checking if both StatusIn and StatusOut are "Y"
            if (record.StatusIn == "Y" && record.StatusOut == "Y")
            {
                return issues;
            }

            // === Additional Checks ===
            // Check for missing TimeIn
            if (!record.TimeIn.HasValue && record.StatusIn == "N")
            {
                issues.Add("Tiada TimeIn");
            }

            // Check for missing TimeOut
            if (!record.TimeOut.HasValue && record.StatusOut == "N")
            {
                issues.Add("Tiada TimeOut");
            }


            // Check if roster times are available (MOVED AFTER STATUS CHECKS)
            if (!record.Roster_TImeIn.HasValue || !record.Roster_Timeout.HasValue)
            {
                return issues;
            }

            var rosterTimeIn = record.Roster_TImeIn.Value;
            var rosterTimeOut = record.Roster_Timeout.Value;

            // Calculate 2-hour thresholds for severe issues
            var twoHourThreshold = TimeSpan.FromHours(2);


            // 🔍 CHECK FOR LATE ARRIVAL (DATANG LEWAT) - ALWAYS CHECK INDEPENDENTLY
            if (record.TimeIn.HasValue)
            {
                var actualTimeIn = record.TimeIn.Value;
                var lateDifference = actualTimeIn - rosterTimeIn;


                if (lateDifference > twoHourThreshold)
                {
                    // Only add Ponteng Separuh Hari (TimeIn) if StatusIn is not "Y"
                    if (record.StatusIn != "Y")
                    {
                        issues.Add("Ponteng Separuh Hari (TimeIn)");
                    }
                    else
                    {
                    }
                }
                else if (lateDifference.TotalMinutes > 0) // Only add if actually late (positive difference)
                {
                    issues.Add("Datang Lewat");
                }
                else
                {
                }
            }
            else
            {
            }

            // 🔍 CHECK FOR EARLY DEPARTURE (BALIK AWAL) - ALWAYS CHECK INDEPENDENTLY
            if (record.TimeOut.HasValue)
            {
                var actualTimeOut = record.TimeOut.Value;
                TimeSpan earlyDifference;

                // Check if this is a night shift (roster spans midnight)
                if (rosterTimeOut.TimeOfDay < rosterTimeIn.TimeOfDay) // Night shift crosses midnight
                {

                    // For night shifts, calculate the difference using TimeOfDay only
                    // The roster TimeOut is expected to be the next day, so we need to handle that

                    TimeSpan expectedTimeOut = rosterTimeOut.TimeOfDay;
                    TimeSpan actualTimeOutTime = actualTimeOut.TimeOfDay;

                    // Calculate early difference for night shift
                    // If actual checkout is before expected checkout time (considering it's next day)
                    if (actualTimeOutTime <= expectedTimeOut)
                    {
                        // Normal case: checking out in the morning (before or at expected time)
                        earlyDifference = expectedTimeOut - actualTimeOutTime;
                    }
                    else
                    {
                        // Edge case: checking out in the evening (same day as check-in)
                        // This means they left very early (same day), so calculate from next day
                        earlyDifference = TimeSpan.FromDays(1) - (actualTimeOutTime - expectedTimeOut);
                    }


                    if (earlyDifference > twoHourThreshold)
                    {
                        // Only add Ponteng Separuh Hari (TimeOut) if StatusOut is not "Y"
                        if (record.StatusOut != "Y")
                        {
                            issues.Add("Ponteng Separuh Hari (TimeOut)");
                        }
                        else
                        {
                        }
                    }
                    else if (earlyDifference.TotalMinutes > 0) // Only add if actually early (positive difference)
                    {
                        issues.Add("Balik Awal");
                    }
                    else
                    {
                    }
                }
                else // Regular day shift
                {
                    earlyDifference = rosterTimeOut - actualTimeOut;

                    if (earlyDifference > twoHourThreshold)
                    {
                        // Only add Ponteng Separuh Hari (TimeOut) if StatusOut is not "Y"
                        if (record.StatusOut != "Y")
                        {
                            issues.Add("Ponteng Separuh Hari (TimeOut)");
                        }
                        else
                        {
                        }
                    }
                    else if (earlyDifference.TotalMinutes > 0) // Only add if actually early (positive difference)
                    {
                        issues.Add("Balik Awal");
                    }
                    else
                    {
                    }
                }
            }
            else
            {
            }

            return issues;
        }

        public async Task<IActionResult> ViewKesalahan()
        {
            var loggedInUsername = HttpContext.Session.GetString("Username");

            if (string.IsNullOrEmpty(loggedInUsername))
            {
                return Unauthorized(); // Or redirect to login
            }

            var records = await _context.tbl_ATTSemakanV1
                .Where(x => x.UpdatedBy == loggedInUsername)
                .OrderByDescending(x => x.Trk)
                .ToListAsync();

            return View(records);
        }


        [HttpGet]
        public async Task<IActionResult> GetSemakanDetails(int idSemakan)
        {
            try
            {
                var semakanDetails = await _context.tbl_ATTSemakanV1
                    .FirstOrDefaultAsync(x => x.IdSemakan == idSemakan);

                if (semakanDetails == null)
                {
                    return NotFound("Semakan record not found");
                }

                return PartialView("_SemakanDetailsPartial", semakanDetails);
            }
            catch (Exception ex)
            {
                return BadRequest($"Error retrieving semakan details: {ex.Message}");
            }
        }

    }
}






























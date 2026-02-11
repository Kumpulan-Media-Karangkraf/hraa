using System.ComponentModel.DataAnnotations;

namespace HRAnalysis.Models.ViewModel
{
    public class AttKesalahanSearchViewModel
    {
        [Display(Name = "Staff ID")]
        public string? SearchIdStaff { get; set; }

        [Display(Name = "Staff Name")]
        public string? SearchNama { get; set; }

        [Display(Name = "Date From")]
        [DataType(DataType.Date)]
        public DateTime? DateFrom { get; set; }

        [Display(Name = "Date To")]
        [DataType(DataType.Date)]
        public DateTime? DateTo { get; set; }

        public DateTime? Roster_TImeIn { get; set; }
        public DateTime? Roster_TimeOut { get; set; }

        public string SearchSyrt { get; set; } = "";
        public string SearchJab { get; set; } = "";
        public string SearchBhgn { get; set; } = "";
        public string SearchJaw { get; set; } = "";

        // NEW: Add this property for the dropdown selection
        [Display(Name = "Pilih Nama Staf")]
        public string? SearchSelectedNama { get; set; }

        // NEW: Staff search with autocomplete
        [Display(Name = "Cari Staf")]
        public string? SearchStaff { get; set; }

        // NEW: Selected staff ID from autocomplete
        public string? SelectedStaffId { get; set; }

        // 🆕 NEW: Flag to skip deletion (for ProcessSemakan redirects)
        public bool SkipDelete { get; set; } = false;
        // User selection properties
        public List<string> SelectedUserIds { get; set; } = new List<string>();
        public string UserSearchText { get; set; } = "";

        public bool SkipDeletion { get; set; } = false;

        // Results with JenisKesalahan calculated
        // Add this property to your AttKesalahanSearchViewModel class
        public List<tbl_ATTKesalahan> ExistingKesalahanRecords { get; set; } = new List<tbl_ATTKesalahan>();
        public List<AttKesalahanResultViewModel> SearchResults { get; set; } = new List<AttKesalahanResultViewModel>();
        public List<UserSelectionItem> AvailableUsers { get; set; } = new List<UserSelectionItem>();

        // Selected items for transfer
        public List<string> SelectedItems { get; set; } = new List<string>();

        // Transferred records based on search criteria
        public List<tbl_ATTKesalahan> KesalahanRecords { get; set; } = new List<tbl_ATTKesalahan>();
        public List<v_HRA_AttKesalahan> ViewRecords { get; set; } = new List<v_HRA_AttKesalahan>();

        public bool IsSearchPerformed { get; set; } = false; // NEW


        public int? SelectedRecordId { get; set; }

    }
}
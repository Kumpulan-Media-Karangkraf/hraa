namespace HRAnalysis.Models.ViewModel
{
    public class AttKesalahanResultViewModel
    {
        public string idstaff { get; set; }
        public string Nama { get; set; }
        public DateTime Tarikh { get; set; }
        public DateTime? TimeIn { get; set; }
        public DateTime? TimeOut { get; set; }
        public string? StatusIn { get; set; }
        public string? StatusOut { get; set; }
        public string JenisKesalahan { get; set; }
        public string ShiftType { get; set; }
        public bool HasProblem { get; set; }

        public string Syrt { get; set; } = "";
        public string Jab { get; set; } = "";
        public string Bhgn { get; set; } = "";
        public string Jaw { get; set; } = "";
        public string UpdatedBy { get; set; } = "";
        public int? SelectedRecordId { get; set; } 

        // Additional properties if needed
        public TimeSpan? MasukPagi { get; set; }
        public TimeSpan? KeluarPagi { get; set; }
        public TimeSpan? MasukPetang { get; set; }
        public TimeSpan? KeluarPetang { get; set; }
    }
}

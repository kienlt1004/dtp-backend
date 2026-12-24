namespace Domain.Entities;

public partial class Company : AuditEntity
{
    public string Name { get; set; } = null!;

    public string Email { get; set; } = null!;

    public string Phone { get; set; } = null!;
    public string Address { get; set; } = null!;

    public string TaxCode { get; set; } = null!;
    
    /// <summary>In percent, like every commission rate.</summary>
    public const double DefaultCommissionRate = 10;

    public double CommissionRate { get; set; } = DefaultCommissionRate;

    public bool Licensed { get; set; } = false;

    public virtual ICollection<Tour> Tours { get; set; } = new List<Tour>();
    public virtual ICollection<User> Staffs { get; set; } = new List<User>();

    private Company()
    {
    }

    public Company(string name, string email, string phone, string taxCode, string address, double commissionRate)
    {
        Name = name;
        Email = email;
        Phone = phone;
        TaxCode = taxCode;
        Address = address;
        Licensed = false;
        CommissionRate = commissionRate;
    }

    public void AcceptLicense() => Licensed = true;

    public void Delete() => IsDeleted = true;

    public void UpdateDetails(string name, string email, string phone, string address, string taxCode, double commissionRate)
    {
        Name = name;
        Email = email;
        Phone = phone;
        Address = address;
        TaxCode = taxCode;
        CommissionRate = commissionRate;
    }

    public void AddStaff(User staff) => Staffs.Add(staff);

    public int StaffCount() => Staffs.Count;

    public int TourCount() => Tours.Count;
}
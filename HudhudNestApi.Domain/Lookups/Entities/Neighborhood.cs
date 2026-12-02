using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using HudhudNestApi.Domain.Listings.Entities;


namespace HudhudNestApi.Domain.Lookups.Entities;

public class Neighborhood
{
    public int Id { get; private set; }
    public int DistrictId { get; private set; }
    public string NameAr { get; private set; } = string.Empty;
    public string NameEn { get; private set; } = string.Empty;

    /// <summary>German name; null where none was entered, in which case clients show <see cref="NameEn"/>.</summary>
    public string? NameDe { get; private set; }

    /// <summary>Turkish name (e.g. "Şam" for Damascus); null where none was entered, in which case clients show <see cref="NameEn"/>.</summary>
    public string? NameTr { get; private set; }
    public int SortOrder { get; private set; }
    public bool IsActive { get; private set; } = true;

    // Navigation
    public District? District { get; private set; }
    public ICollection<Property> Properties { get; private set; } = new List<Property>();

    private Neighborhood() { }

    /// <summary>Copies the catalog's German and Turkish names (the Locations table is the source of truth).</summary>
    public void SetTranslations(string? nameDe, string? nameTr)
    {
        NameDe = string.IsNullOrWhiteSpace(nameDe) ? null : nameDe.Trim();
        NameTr = string.IsNullOrWhiteSpace(nameTr) ? null : nameTr.Trim();
    }

    public static Neighborhood Create(int districtId, string nameAr,
        string nameEn = "", int sortOrder = 0)
    {
        return new Neighborhood
        {
            DistrictId = districtId,
            NameAr = nameAr,
            NameEn = nameEn,
            SortOrder = sortOrder
        };
    }
}
using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Agencies.Entities;

/// <summary>
/// A place where an office receives clients: its main office or another branch. An office has at most
/// <see cref="MaxPerAgency"/> branches and exactly one main branch once it has any (the first one added,
/// until the owner picks another).
///
/// Location: the governorate is required, district and neighborhood are optional and follow the same
/// hierarchy as listings. Coordinates are optional but come as a pair; only a branch with coordinates
/// takes part in "offices near me" and on the map. There is no default pin (a governorate centre would be a
/// misleading location), so an office appears there only after its owner places a branch on the map.
///
/// The PostGIS point used by the nearby search is a generated column (migration SQL), like Properties.GeoLocation,
/// so no write path can leave it out of date. Removing a branch is a soft delete.
/// </summary>
public sealed class AgencyBranch : AuditableEntity
{
    public const int MaxPerAgency = 20;
    public const int NameMaxLength = 100;
    public const int AddressMaxLength = 300;
    public const int PhoneMaxLength = 30;

    private AgencyBranch() { }

    public Guid AgencyId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public bool IsMain { get; private set; }

    public int GovernorateId { get; private set; }
    public int? DistrictId { get; private set; }
    public int? NeighborhoodId { get; private set; }

    public string? Address { get; private set; }

    public string? ContactPhone { get; private set; }

    public decimal? Latitude { get; private set; }
    public decimal? Longitude { get; private set; }

    public static AgencyBranch Create(
        Guid agencyId,
        string name,
        int governorateId,
        int? districtId,
        int? neighborhoodId,
        string? address,
        string? contactPhone,
        decimal? latitude,
        decimal? longitude,
        bool isMain,
        DateTime utcNow)
    {
        if (agencyId == Guid.Empty)
            throw new DomainException("معرّف المكتب مطلوب.");

        var branch = new AgencyBranch
        {
            AgencyId = agencyId,
            IsMain = isMain,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
        branch.Apply(name, governorateId, districtId, neighborhoodId, address, contactPhone, latitude, longitude);
        return branch;
    }

    public void Update(
        string name,
        int governorateId,
        int? districtId,
        int? neighborhoodId,
        string? address,
        string? contactPhone,
        decimal? latitude,
        decimal? longitude,
        DateTime utcNow)
    {
        Apply(name, governorateId, districtId, neighborhoodId, address, contactPhone, latitude, longitude);
        UpdatedAt = utcNow;
    }

    public void SetMain(bool isMain, DateTime utcNow)
    {
        if (IsMain == isMain) return;
        IsMain = isMain;
        UpdatedAt = utcNow;
    }

    public void Remove(Guid actorUserId, DateTime utcNow)
    {
        IsDeleted = true;
        DeletedAt = utcNow;
        DeletedByUserId = actorUserId;
        IsMain = false;
        UpdatedAt = utcNow;
    }

    private void Apply(
        string name,
        int governorateId,
        int? districtId,
        int? neighborhoodId,
        string? address,
        string? contactPhone,
        decimal? latitude,
        decimal? longitude)
    {
        var trimmedName = name?.Trim() ?? string.Empty;
        if (trimmedName.Length == 0)
            throw new DomainException("اسم الفرع مطلوب.");
        if (trimmedName.Length > NameMaxLength)
            throw new DomainException($"اسم الفرع يجب ألا يتجاوز {NameMaxLength} حرفًا.");

        if (governorateId <= 0)
            throw new DomainException("محافظة الفرع مطلوبة.");
        if (neighborhoodId is not null && districtId is null)
            throw new DomainException("لا يُحدَّد الحي بلا منطقة.");

        if (latitude.HasValue != longitude.HasValue)
            throw new DomainException("إحداثيات الفرع تأتي معًا: خط العرض وخط الطول.");
        if (latitude is < -90m or > 90m || longitude is < -180m or > 180m)
            throw new DomainException("إحداثيات الفرع خارج النطاق.");

        var trimmedAddress = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
        if (trimmedAddress is { Length: > AddressMaxLength })
            throw new DomainException($"العنوان يجب ألا يتجاوز {AddressMaxLength} حرفًا.");

        var trimmedPhone = string.IsNullOrWhiteSpace(contactPhone) ? null : contactPhone.Trim();
        if (trimmedPhone is { Length: > PhoneMaxLength })
            throw new DomainException($"هاتف الفرع يجب ألا يتجاوز {PhoneMaxLength} حرفًا.");

        Name = trimmedName;
        GovernorateId = governorateId;
        DistrictId = districtId;
        NeighborhoodId = neighborhoodId;
        Address = trimmedAddress;
        ContactPhone = trimmedPhone;
        // Six decimals (about 10 cm) is what the column stores; rounding here keeps the entity and the row equal.
        Latitude = latitude.HasValue ? Math.Round(latitude.Value, 6) : null;
        Longitude = longitude.HasValue ? Math.Round(longitude.Value, 6) : null;
    }
}

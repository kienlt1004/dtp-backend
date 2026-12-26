using System.Runtime.Serialization;
using System.Text.Json.Serialization;

namespace Domain.Entities;

public partial class Destination : AuditEntity
{
    public string Name { get; set; } = null!;

    public string Latitude { get; set; } = null!;

    public string Longitude { get; set; } = null!;

    // The second one is for OData, which could otherwise reach tours and companies with $expand and $filter
    [JsonIgnore]
    [IgnoreDataMember]
    public virtual ICollection<TourDestination> TourDestinations { get; set; } = new List<TourDestination>();
}
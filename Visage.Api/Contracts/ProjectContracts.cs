namespace Visage.Api.Contracts;

public record CreateProjectRequest(string Name, DateTime Date, string RootPath);

public record ProjectSummary(int Id, string Name, DateTime ShootDate, string RootPath, int PhotoCount, int ClusterCount);

public record ProjectDetail(
    int Id,
    string Name,
    DateTime ShootDate,
    string RootPath,
    IReadOnlyList<ClusterSummary> Clusters);

public record ClusterSummary(int Id, string Name, int SortIndex, string Kind, int PhotoCount, string? RepresentativeFacePath = null);

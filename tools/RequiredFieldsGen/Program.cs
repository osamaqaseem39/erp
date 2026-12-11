// Writes the frontend's src/schema/required.generated.json (FRM-001):
//   dotnet run --project tools/RequiredFieldsGen -- <frontend>/src/schema/required.generated.json
// Re-run when an API validator changes, so forms mark the same fields the API requires.
using System.Text.Json;
using FluentValidation;
using FluentValidation.Validators;

// Lists, per request DTO, the members its API validator always requires (NotEmpty/NotNull with no When/Unless).
var asm = typeof(ERP.Api.Validators.BaseValidator<>).Assembly;
var result = new SortedDictionary<string, List<string>>();
foreach (var t in asm.GetTypes().Where(t => !t.IsAbstract && !t.IsGenericTypeDefinition && typeof(IValidator).IsAssignableFrom(t)))
{
    if (t.GetConstructor(Type.EmptyTypes) == null) continue;
    IValidator v;
    try { v = (IValidator)Activator.CreateInstance(t)!; } catch { continue; }
    var dto = t.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IValidator<>))?.GetGenericArguments()[0];
    if (dto == null) continue;
    var names = new List<string>();
    foreach (var rule in v.CreateDescriptor().Rules)
    {
        if (rule.HasCondition || rule.HasAsyncCondition || string.IsNullOrEmpty(rule.PropertyName) || rule.PropertyName.Contains('.')) continue;
        var req = rule.Components.Any(c => !c.HasCondition && !c.HasAsyncCondition
            && (c.Validator is INotEmptyValidator || c.Validator is INotNullValidator));
        if (!req) continue;
        var n = char.ToLowerInvariant(rule.PropertyName[0]) + rule.PropertyName[1..];
        if (n is "tenantId" or "createdBy" or "updatedBy" or "companyId" or "id" or "userId") continue;
        if (!names.Contains(n)) names.Add(n);
    }
    if (names.Count == 0) continue;
    if (result.TryGetValue(dto.Name, out var existing)) names = existing.Union(names).ToList();
    result[dto.Name] = names;
}
var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
File.WriteAllText(args[0], json + "\n");
Console.WriteLine($"{result.Count} DTOs");

using System.Text.Json;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using MIniProject.ViewModels;

namespace MIniProject.Services;

/// <summary>PRG helpers so check-in lookup/preview survives a redirect back to Home or CheckIn.</summary>
public static class StaffCheckInTempData
{
    public const string PreviewKey = "StaffCheckInPreview";
    public const string LastMemberNameKey = "StaffCheckInLastMemberName";
    public const string LastMemberPlanKey = "StaffCheckInLastMemberPlan";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static void StorePreview(ITempDataDictionary tempData, CheckInPreviewViewModel? preview)
    {
        if (preview is null)
        {
            tempData.Remove(PreviewKey);
            return;
        }

        tempData[PreviewKey] = JsonSerializer.Serialize(preview, JsonOptions);
    }

    public static void StoreLastMember(ITempDataDictionary tempData, string? fullName, string? planName)
    {
        if (!string.IsNullOrWhiteSpace(fullName))
        {
            tempData[LastMemberNameKey] = fullName;
        }

        if (!string.IsNullOrWhiteSpace(planName))
        {
            tempData[LastMemberPlanKey] = planName;
        }
    }

    public static void RestoreToViewBag(ITempDataDictionary tempData, dynamic viewBag)
    {
        if (tempData.Peek(PreviewKey) is string previewJson && !string.IsNullOrWhiteSpace(previewJson))
        {
            try
            {
                viewBag.ScanPreview = JsonSerializer.Deserialize<CheckInPreviewViewModel>(previewJson, JsonOptions);
            }
            catch (JsonException)
            {
                // Ignore corrupt TempData and continue with an empty preview.
            }

            tempData.Remove(PreviewKey);
        }

        if (tempData.Peek(LastMemberNameKey) is string lastName && !string.IsNullOrWhiteSpace(lastName))
        {
            viewBag.LastMemberName = lastName;
            tempData.Remove(LastMemberNameKey);
        }

        if (tempData.Peek(LastMemberPlanKey) is string lastPlan && !string.IsNullOrWhiteSpace(lastPlan))
        {
            viewBag.LastMemberPlan = lastPlan;
            tempData.Remove(LastMemberPlanKey);
        }
    }
}

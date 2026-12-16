using Domain.Enums;

namespace Presentation.Helpers;

// ************************************************************************************************
// AttendanceStatusLabels — maps `AttendanceStatus` to badge label text and CSS classes for the UI.
// ************************************************************************************************
// Consumers: `EventDetails.cshtml` hero, `_HorizontalEventCard`, `_VerticalEventCard` (current user RSVP only).
// Domain status comes from `EventAttendance` / join POST.
// Copy/CSS changes are presentation-only; RSVP logic lives in `EventsController` join/leave.
// ************************************************************************************************
public static class AttendanceStatusLabels
{
    // Provisional attendance can grant access without allowing an RSVP. Keep recorded responses visible.
    public static AttendanceStatus? VisibleBadgeStatus(AttendanceStatus? status, bool canRsvp) =>
        !canRsvp && (status is AttendanceStatus.Pending or AttendanceStatus.Maybe) ? null : status;

    // ************************************************************************************************
    // BadgeLabel — short English label for one attendance status.
    // Pending and Maybe both prompt for a response when RSVPs are enabled.
    // Single source for consistent badge text across cards and event details.
    // Uses `BadgeCssClass` for pairing on event cards and event details hero.
    // Changing labels updates all badges; does not change stored enum values.
    // ************************************************************************************************
    public static string BadgeLabel(AttendanceStatus status) =>
        status switch
        {
            AttendanceStatus.Accepted => "Attending",
            AttendanceStatus.Declined => "Declined",
            _ => "RSVP needed",
        };

    // ************************************************************************************************
    // BadgeCssClass — Bootstrap-style badge colour class per attendance status.
    // green / red / gray badge classes from `common.css` because host and guest see the same colour language for RSVP state.
    // Uses `BadgeLabel`; hero guest badge on `EventDetails` when not manager. CSS-only; class names must exist in stylesheet.
    // ************************************************************************************************
    public static string BadgeCssClass(AttendanceStatus status) =>
        status switch
        {
            AttendanceStatus.Accepted => "badge-green",
            AttendanceStatus.Declined => "badge-red",
            _ => "badge-gray",
        };

    // ************************************************************************************************
    // RoleBadgeCssClass — CSS class for Creator / Owner / Co-owner role pills.
    // Returns `badge-purple` for role badges on cards and event hero because role is separate from attendance status (you can be Owner and Declined).
    // Uses `EventDetails` `roleBadge` string; card partials `roleBadge` from roles. Visual only.
    // ************************************************************************************************
    public static string RoleBadgeCssClass => "badge-purple";
}

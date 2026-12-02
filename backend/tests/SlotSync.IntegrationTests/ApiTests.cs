using System.Net;
using System.Net.Http.Json;
using SlotSync.Application.Auth;
using SlotSync.Application.Availability;
using SlotSync.Application.Bookings;
using SlotSync.Application.Catalog;
using SlotSync.Application.Common;
using SlotSync.Application.Payments;
using SlotSync.Application.Resources;
using SlotSync.Domain.Enums;

namespace SlotSync.IntegrationTests;

// IClassFixture: one API + database shared by all tests in this class (fast); each test uses its own users/rooms.
public class ApiTests(SlotSyncFactory factory) : IClassFixture<SlotSyncFactory>
{
    private static readonly TimeZoneInfo Ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
    private static readonly System.Text.Json.JsonSerializerOptions Json = SlotSyncFactory.Json;

    // ---------------- Authentication ----------------

    [Fact]
    public async Task Register_then_login_returns_a_jwt_and_me_works()
    {
        var client = await factory.ClientAsAsync(UserRole.Member);
        var me = await client.GetFromJsonAsync<MeDto>("/api/auth/me", Json);
        Assert.Equal(["Member"], me!.Roles);
        Assert.Equal(["workspace.book"], me.Permissions);
    }

    [Fact]
    public async Task Wrong_password_returns_401()
    {
        var email = $"u{Guid.NewGuid():N}@test.dev";
        await factory.CreateClient().PostAsJsonAsync("/api/auth/register", new RegisterRequest("Una Test", email, "Password123!"));
        var res = await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest(email, "WrongPass1"));
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Duplicate_email_returns_409_and_invalid_input_returns_400()
    {
        var email = $"u{Guid.NewGuid():N}@test.dev";
        var c = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest("Una Test", email, "Password123!"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest("Una Test", email, "Password123!"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest("U", "not-an-email", "short"))).StatusCode);
    }

    [Fact]
    public async Task Protected_endpoint_without_token_returns_401()
    {
        var res = await factory.CreateClient().GetAsync("/api/bookings/my");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    // ---------------- Authorization ----------------

    [Fact]
    public async Task Member_cannot_create_spaces_or_view_analytics()
    {
        var member = await factory.ClientAsAsync(UserRole.Member);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/resources", NewResource(1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/analytics/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/users")).StatusCode);
    }

    [Fact]
    public async Task Host_cannot_edit_another_hosts_space()
    {
        var (_, resourceId) = await CreateSpaceAsync();
        var otherHost = await factory.ClientAsAsync(UserRole.Host);
        var res = await otherHost.PutAsJsonAsync($"/api/resources/{resourceId}", NewResource(1));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Admin_can_list_users()
    {
        var admin = await factory.ClientAsAsync(UserRole.Admin);
        var page = await admin.GetFromJsonAsync<PagedResult<UserDto>>("/api/users", Json);
        Assert.True(page!.TotalCount >= 1);
    }

    // ---------------- Resource CRUD ----------------

    [Fact]
    public async Task Host_creates_updates_and_deactivates_a_space()
    {
        var (host, id) = await CreateSpaceAsync();

        var update = NewResource((await host.GetFromJsonAsync<ResourceDetailDto>($"/api/resources/{id}", Json))!.LocationId) with { Name = "Renamed Room", Capacity = 8 };
        var updated = await (await host.PutAsJsonAsync($"/api/resources/{id}", update)).Content.ReadFromJsonAsync<ResourceDetailDto>(Json);
        Assert.Equal("Renamed Room", updated!.Name);
        Assert.Equal(8, updated.Capacity);

        Assert.Equal(HttpStatusCode.NoContent, (await host.DeleteAsync($"/api/resources/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await factory.CreateClient().GetAsync($"/api/resources/{id}")).StatusCode); // hidden from public
    }

    // ---------------- Booking + payment + conflicts ----------------

    [Fact]
    public async Task Book_pay_and_overlap_returns_409()
    {
        var (_, roomId) = await CreateSpaceAsync();
        var member = await factory.ClientAsAsync(UserRole.Member);

        var res = await member.PostAsJsonAsync("/api/bookings", Booking(roomId, 10, 0, 11, 0));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var booking = (await res.Content.ReadFromJsonAsync<BookingDto>(Json))!;
        Assert.Equal(BookingStatus.Pending, booking.Status);

        var pay = await member.PostAsJsonAsync($"/api/bookings/{booking.Id}/pay", new PayRequest(null));
        Assert.Equal(PaymentStatus.Succeeded, (await pay.Content.ReadFromJsonAsync<PaymentDto>(Json))!.Status);
        Assert.Equal(BookingStatus.Confirmed, (await member.GetFromJsonAsync<BookingDto>($"/api/bookings/{booking.Id}", Json))!.Status);

        var other = await factory.ClientAsAsync(UserRole.Member);
        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsJsonAsync("/api/bookings", Booking(roomId, 10, 30, 11, 30))).StatusCode);
        // 15-minute buffer: 11:00 is blocked, 11:15 is allowed.
        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsJsonAsync("/api/bookings", Booking(roomId, 11, 0, 12, 0))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await other.PostAsJsonAsync("/api/bookings", Booking(roomId, 11, 15, 12, 15))).StatusCode);
    }

    [Fact] // The key race-condition test: 10 users click "Book" for the same slot at the same moment.
    public async Task Concurrent_requests_for_the_same_slot_create_exactly_one_booking()
    {
        var (_, roomId) = await CreateSpaceAsync();
        var clients = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => factory.ClientAsAsync(UserRole.Member)));

        var responses = await Task.WhenAll(clients.Select(c => c.PostAsJsonAsync("/api/bookings", Booking(roomId, 14, 0, 15, 0))));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(9, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Users_cannot_see_each_others_bookings()
    {
        var (_, roomId) = await CreateSpaceAsync();
        var owner = await factory.ClientAsAsync(UserRole.Member);
        var booking = await (await owner.PostAsJsonAsync("/api/bookings", Booking(roomId, 16, 0, 17, 0))).Content.ReadFromJsonAsync<BookingDto>(Json);

        var stranger = await factory.ClientAsAsync(UserRole.Member);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/bookings/{booking!.Id}")).StatusCode);
    }

    [Fact]
    public async Task Cancel_returns_cancelled_booking_and_frees_the_slot()
    {
        var (_, roomId) = await CreateSpaceAsync();
        var member = await factory.ClientAsAsync(UserRole.Member);
        var booking = await (await member.PostAsJsonAsync("/api/bookings", Booking(roomId, 9, 0, 10, 0))).Content.ReadFromJsonAsync<BookingDto>(Json);

        var cancelled = await (await member.DeleteAsync($"/api/bookings/{booking!.Id}")).Content.ReadFromJsonAsync<BookingDto>(Json);
        Assert.Equal(BookingStatus.Cancelled, cancelled!.Status);
        Assert.Equal(HttpStatusCode.Created, (await member.PostAsJsonAsync("/api/bookings", Booking(roomId, 9, 0, 10, 0))).StatusCode);
    }

    // ---------------- Availability ----------------

    [Fact]
    public async Task Availability_search_excludes_booked_time()
    {
        var (_, roomId) = await CreateSpaceAsync();
        var member = await factory.ClientAsAsync(UserRole.Member);
        await member.PostAsJsonAsync("/api/bookings", Booking(roomId, 12, 0, 13, 0));

        var day = await factory.CreateClient().GetFromJsonAsync<DayAvailabilityDto>(
            $"/api/availability?resourceId={roomId}&date={Tomorrow:yyyy-MM-dd}", Json);
        Assert.Single(day!.Busy);

        var search = await (await factory.CreateClient().PostAsJsonAsync("/api/availability/search",
            new AvailabilitySearchRequest(Tomorrow, 60, 2))).Content.ReadFromJsonAsync<List<ResourceSlotsDto>>(Json);
        var room = Assert.Single(search!, r => r.ResourceId == roomId);
        var noon = Utc(12, 0);
        Assert.DoesNotContain(room.Slots, s => s.StartUtc < noon.AddHours(1).AddMinutes(15) && noon.AddMinutes(-15) < s.EndUtc);
    }

    [Fact]
    public async Task Calendar_webhook_requires_the_shared_secret()
    {
        var c = factory.CreateClient();
        var bad = await c.PostAsJsonAsync("/api/integrations/calendar/webhook", new { externalEventId = "x", eventType = "deleted" });
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);

        c.DefaultRequestHeaders.Add("X-Webhook-Secret", "test-secret");
        var ok = await c.PostAsJsonAsync("/api/integrations/calendar/webhook", new { externalEventId = "x", eventType = "deleted" });
        Assert.Equal(HttpStatusCode.Accepted, ok.StatusCode);
    }

    [Fact] // Tests run as "Testing": API docs must not be published outside Development unless opted in.
    public async Task Swagger_is_not_exposed_outside_development()
    {
        var c = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/swagger/index.html")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/openapi/v1.json")).StatusCode);
    }

    // ---------------- helpers ----------------

    private static DateOnly Tomorrow => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Ist)).AddDays(1);

    private static DateTime Utc(int h, int m) => TimeZoneInfo.ConvertTimeToUtc(Tomorrow.ToDateTime(new TimeOnly(h, m)), Ist);

    private static CreateBookingRequest Booking(int roomId, int h1, int m1, int h2, int m2) =>
        new(roomId, Utc(h1, m1), Utc(h2, m2), 2, "Integration test");

    private static SaveResourceRequest NewResource(int locationId) => new(
        "Test Room", null, locationId, 1, 6, 100_000, "Whiteboard", null, true,
        new PolicyDto(15, 30, 240, 30, 24),
        Enum.GetValues<DayOfWeek>().Select(d => new AvailabilityRuleDto(d, new TimeOnly(6, 0), new TimeOnly(22, 0))).ToList());

    private async Task<(HttpClient Host, int ResourceId)> CreateSpaceAsync()
    {
        var cityId = await factory.SeedCityAndCategoryAsync();
        var host = await factory.ClientAsAsync(UserRole.Host);
        var loc = await host.PostAsJsonAsync("/api/locations", new SaveLocationRequest("Test Building", "1 Test Rd", null, cityId));
        Assert.Equal(HttpStatusCode.Created, loc.StatusCode);
        var location = (await loc.Content.ReadFromJsonAsync<LocationDto>(Json))!;

        var res = await host.PostAsJsonAsync("/api/resources", NewResource(location.Id));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (host, (await res.Content.ReadFromJsonAsync<ResourceDetailDto>(Json))!.Id);
    }
}

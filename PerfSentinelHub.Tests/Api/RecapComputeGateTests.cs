using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using PerfSentinelHub.Api;

namespace PerfSentinelHub.Tests.Api;

public sealed class RecapComputeGateTests
{
    [Fact]
    public void One_caller_holds_two_places_and_leaves_the_rest_to_others()
    {
        using var gate = new RecapComputeGate();

        Assert.True(gate.TryEnter("alice"));
        Assert.True(gate.TryEnter("alice"));
        Assert.False(gate.TryEnter("alice"));
        Assert.True(gate.TryEnter("bob"));
        gate.Exit("alice");
        Assert.True(gate.TryEnter("alice"));
    }

    // Hub:Auth without Hub:Access signs a user in with no subject: the session name still keys the gate,
    // or one signed-in user could take every place.
    [Fact]
    public void A_signed_in_caller_with_no_subject_is_keyed_by_the_session_name()
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "cookie"))
        };

        Assert.Equal("alice", ApiEndpoints.RecapGateCaller(context));
        Assert.Null(ApiEndpoints.RecapGateCaller(new DefaultHttpContext()));
    }

    [Fact]
    public void A_caller_with_no_identity_is_held_by_the_total_alone()
    {
        using var gate = new RecapComputeGate();

        var entered = Enumerable.Range(0, RecapComputeGate.MaxRunning + 1).Count(_ => gate.TryEnter(null));

        Assert.Equal(RecapComputeGate.MaxRunning, entered);
    }
}

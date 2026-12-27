package network.method.client;

import java.util.List;

public final class SubscriptionsTest {
    private static final String ORIGIN = "https://sub.example.invalid/list?token=test-only";
    private static final String LOCAL = "http://127.0.0.1/list";

    private static Runnable reply(int status, String location, Runnable next) {
        return () -> {
            TestWeb.status = status;
            TestWeb.location = location;
            TestWeb.beforeReply = next;
        };
    }

    private static void blocked(String url, Runnable responses, int expectedRequests) throws Exception {
        TestWeb.requests.clear();
        TestWeb.disconnected = 0;
        TestWeb.beforeReply = responses;
        try {
            Subscriptions.fetch(url);
            throw new AssertionError("accepted unsafe address");
        } catch (Subscriptions.Failure expected) {
            if (expected.getMessage().contains("test-only")) throw new AssertionError("token in error");
        }
        if (TestWeb.requests.size() != expectedRequests || TestWeb.disconnected != expectedRequests)
            throw new AssertionError("unexpected request or unclosed connection");
    }

    public static void main(String[] args) throws Exception {
        TestWeb.install();
        Runnable ok = reply(200, null, null);
        for (int status : new int[]{300, 301, 302, 303, 307, 308}) {
            TestWeb.requests.clear();
            TestWeb.beforeReply = reply(status, "relative", reply(302, "//cdn.example.invalid/next", ok));
            if (!TestWeb.body.equals(Subscriptions.fetch(ORIGIN))
                    || !TestWeb.requests.equals(List.of(ORIGIN,
                        "https://sub.example.invalid/relative", "https://cdn.example.invalid/next")))
                throw new AssertionError("relative or CDN redirect");
            blocked(ORIGIN, reply(status, LOCAL, ok), 1);
        }
        blocked(LOCAL, reply(301, ORIGIN, reply(307, LOCAL, ok)), 2);
        for (String location : new String[]{null, "", "  ", "file:///test-only", "ftp://example.invalid",
                "https://user:test-only@cdn.example.invalid", "https://example.invalid:99999",
                "HTTP://sub.example.invalid/test-only"}) {
            blocked(ORIGIN, reply(302, location, ok), 1);
        }
        blocked("https://user:test-only@sub.example.invalid", ok, 0);
        blocked(ORIGIN, reply(302, "/loop", null), 6);
        Runnable five = ok;
        for (int i = 0; i < 5; i++) five = reply(307, "/" + i, five);
        TestWeb.beforeReply = five;
        if (!TestWeb.body.equals(Subscriptions.fetch(ORIGIN))) throw new AssertionError("five redirects");
        TestWeb.beforeReply = ok;
        if (!TestWeb.body.equals(Subscriptions.fetch(LOCAL))) throw new AssertionError("direct local HTTP");
        System.out.println("OK relative and CDN redirects, no HWID, downgrade blocked per hop, five-hop cap, local HTTP");
    }
}

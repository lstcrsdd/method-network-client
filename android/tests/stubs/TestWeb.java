package network.method.client;

import java.io.ByteArrayInputStream;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLStreamHandler;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;

/** Each host test runs in its own JVM. Never open a socket for a fixture URL. */
final class TestWeb extends URLStreamHandler {
    static final List<String> requests = new ArrayList<>();
    static int disconnected;
    static Runnable beforeReply;
    static int status = 200;
    static String location;
    static String body = "ss://sample";

    static void install() {
        URL.setURLStreamHandlerFactory(protocol -> {
            if (protocol.equals("http") || protocol.equals("https")) return new TestWeb();
            return null;
        });
    }

    @Override protected HttpURLConnection openConnection(URL url) {
        requests.add(url.toString());
        return new HttpURLConnection(url) {
            @Override public int getResponseCode() {
                if (getInstanceFollowRedirects() || getUseCaches())
                    throw new AssertionError("automatic redirects or caching enabled");
                if (!getRequestProperties().keySet().equals(java.util.Set.of("User-Agent")))
                    throw new AssertionError("unexpected headers");
                Runnable event = beforeReply;
                beforeReply = null;
                if (event != null) event.run();
                return status;
            }
            @Override public String getHeaderField(String key) {
                return "Location".equalsIgnoreCase(key) ? location : null;
            }
            @Override public InputStream getInputStream() {
                if (status != 200) throw new AssertionError("read a non-success body");
                return new ByteArrayInputStream(body.getBytes(StandardCharsets.UTF_8));
            }
            @Override public void disconnect() { disconnected++; }
            @Override public void connect() {}
            @Override public boolean usingProxy() { return false; }
        };
    }
}

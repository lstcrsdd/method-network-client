package network.method.client;

import android.content.Context;
import android.content.SharedPreferences;
import java.util.List;
import org.json.JSONArray;
import org.json.JSONObject;

/** Drive real Store writes at deterministic points in a simulated refresh. */
public final class StoreTest {
    static final String A = "https://a.example.invalid/sub?token=test-only";
    static final String B = "https://b.example.invalid/sub";

    private static void check(boolean ok, String step) {
        if (!ok) throw new AssertionError(step);
    }

    public static void main(String[] args) {
        TestWeb.install();
        Context context = new Context();
        Store worker = new Store(context), other = new Store(context);
        Store.PendingImport batch = worker.beginImport();
        check(batch.add(A).ok && batch.add(B).ok, "import two sources");
        check(worker.subscriptions().equals(List.of(A, B)), "both sources saved");

        TestWeb.beforeReply = () -> check(other.removeSource(A), "remove");
        check(!batch.add(A).ok, "stale reply after removal");
        check(worker.subscriptions().equals(List.of(B)) && worker.profileCount() == 1, "preserve B");
        int requests = TestWeb.requests.size();
        check(!batch.add(A).ok && TestWeb.requests.size() == requests, "do not request a removed URL");
        check(worker.beginImport().add(A).ok, "explicit re-import");
        check(!batch.add(A).ok, "old queue after re-import");

        TestWeb.beforeReply = other::clear;
        check(!worker.beginImport().add(B).ok && worker.profileCount() == 0
                && worker.subscriptions().isEmpty(), "forget during request");
        Secrets.beforeSeal = other::clear;
        check(!worker.beginImport().add(A).ok && worker.sources().length() == 0,
                "forget between parsing and apply");

        TestWeb.beforeReply = () -> check(other.beginImport().add(B).ok, "newer update");
        check(!worker.beginImport().add(A).ok && worker.subscriptions().equals(List.of(B)),
                "stale reply cannot overwrite newer edit");
        SharedPreferences prefs = context.getSharedPreferences("method-store", 0);
        String backup = prefs.getString("sources", null);
        prefs.edit().putString("sources", "sealed:unavailable").apply();
        check(!worker.beginImport().add(A).ok && !other.removeSource(B), "do not replace unreadable data");
        check("sealed:unavailable".equals(prefs.getString("sources", null)), "keep original");
        prefs.edit().putString("sources", backup).apply();
        check(worker.sources().length() == 1 && worker.subscriptions().equals(List.of(B)), "recover");

        TestWeb.beforeReply = () -> { throw new IllegalStateException(A); };
        Store.Result failure = worker.beginImport().add(A);
        check(!failure.ok && !failure.message.contains("test-only"), "no subscription token in error");

        other.clear();
        prefs.edit().putString("profiles", "[{\"host\":\"old.example.invalid\"}]")
                .putString("subscriptions", new JSONArray().put(A).toString()).apply();
        check(worker.sources().getJSONObject(0).getString("url").equals(A), "legacy source attached");
        check(Secrets.isSealed(prefs.getString("profiles", ""))
                && Secrets.isSealed(prefs.getString("subscriptions", "")), "legacy migration requested");
        check(worker.beginImport().add(A).ok && worker.profileCount() == 1, "replace migrated profile");
        check(worker.beginImport().add("ss://manual").ok && worker.profileCount() == 2, "manual addition");
        System.out.println("OK queued, in-flight and pre-commit deletion, re-import, stale update, unreadable store, safe errors, migration");
    }
}

// Host-only substitutes for the JNI parser and Android Keystore.
final class MethodCore {
    static boolean isAvailable() { return true; }
    static String parseMany(String text) {
        JSONObject profile = new JSONObject().put("host", text).put("port", 443)
                .put("protocol", "test").put("parameters", new JSONObject());
        return new JSONObject().put("profiles", new JSONArray().put(profile)).toString();
    }
}

final class Secrets {
    static Runnable beforeSeal;
    static boolean isSealed(String value) { return value.startsWith("sealed:"); }
    static String seal(String plain) {
        Runnable event = beforeSeal;
        beforeSeal = null;
        if (event != null) event.run();
        return "sealed:" + plain;
    }
    static String open(String stored) {
        if (stored.equals("sealed:unavailable")) throw new IllegalStateException("unavailable");
        return isSealed(stored) ? stored.substring(7) : stored;
    }
}

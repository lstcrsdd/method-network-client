package network.method.client;

import org.json.JSONArray;
import org.json.JSONObject;

import java.util.Collections;
import java.util.HashSet;
import java.util.Set;

/** Решение для того же набора UID, который был передан VpnService.Builder. */
final class TunnelAccess {
    // Локальная метка в метаданных libbox, не имя пользователя с устройства.
    static final String APPROVED = "method-verified-owner";
    private final boolean only;
    private final Set<Integer> uids;

    TunnelAccess(boolean only, Set<Integer> uids) {
        this.only = only;
        this.uids = Collections.unmodifiableSet(new HashSet<>(uids));
    }

    boolean allows(int uid) {
        return uid >= 0 && only == uids.contains(uid);
    }

    // Неизвестный владелец, в том числе отсутствие ProcessInfo, не проходит.
    // Проверяем только вход TUN, до sniff, DNS и пользовательских сценариев.
    static void protect(JSONObject config) throws Exception {
        JSONObject tun = config.getJSONArray("inbounds").getJSONObject(0);
        if (!"tun".equals(tun.getString("type")) || tun.getString("tag").isEmpty())
            throw new IllegalStateException("Нет входа TUN");
        JSONObject route = config.getJSONObject("route");
        JSONArray rules = route.getJSONArray("rules");
        JSONObject guard = new JSONObject().put("type", "logical").put("mode", "and")
                .put("rules", new JSONArray()
                        .put(new JSONObject().put("inbound", tun.getString("tag")))
                        .put(new JSONObject().put("user", APPROVED).put("invert", true)))
                .put("action", "reject");
        JSONArray guarded = new JSONArray().put(guard);
        for (int i = 0; i < rules.length(); ++i) guarded.put(rules.get(i));
        route.put("rules", guarded);
    }
}

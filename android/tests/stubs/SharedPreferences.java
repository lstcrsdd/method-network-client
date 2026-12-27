package android.content;

import java.util.HashMap;
import java.util.Map;

// Only the in-memory visibility of Editor.apply() matters for these tests.
public final class SharedPreferences {
    private final Map<String, String> values = new HashMap<>();
    public String getString(String key, String fallback) { return values.getOrDefault(key, fallback); }
    public Editor edit() { return new Editor(); }
    public final class Editor {
        private final Map<String, String> pending = new HashMap<>();
        public Editor putString(String key, String value) { pending.put(key, value); return this; }
        public Editor remove(String key) { return putString(key, null); }
        public void apply() {
            pending.forEach((key, value) -> {
                if (value == null) values.remove(key);
                else values.put(key, value);
            });
        }
    }
}

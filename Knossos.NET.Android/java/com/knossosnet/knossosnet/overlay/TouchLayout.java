package com.knossosnet.knossosnet.overlay;

import android.content.Context;
import android.util.Log;
import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;

/** Reads the packaged default or a layout validated and resolved by Knossos before launch. */
public final class TouchLayout {
    final int initialHudMode;
    final List<Element> elements = new ArrayList<>();

    private TouchLayout(String json) throws JSONException {
        JSONObject root = new JSONObject(json);
        if (root.optInt("schemaVersion", 1) != 1) throw new JSONException("Unsupported touch layout");
        initialHudMode = root.optInt("initialHudMode", 1);
        JSONArray items = root.getJSONArray("elements");
        for (int index = 0; index < items.length(); index++) elements.add(new Element(items.getJSONObject(index)));
    }

    public static TouchLayout load(Context context, String layout) {
        if (layout != null) {
            try {
                return new TouchLayout(layout);
            } catch (JSONException error) {
                Log.w("FSOTouch", "Could not read the supplied layout. Loading the default.", error);
            }
        }
        try (InputStream input = context.getAssets().open("touch-default.json")) {
            ByteArrayOutputStream bytes = new ByteArrayOutputStream();
            byte[] buffer = new byte[4096];
            int count;
            while ((count = input.read(buffer)) != -1) bytes.write(buffer, 0, count);
            return new TouchLayout(new String(bytes.toByteArray(), StandardCharsets.UTF_8));
        } catch (IOException | JSONException error) {
            throw new IllegalStateException("Could not read the packaged touch layout", error);
        }
    }

    static final class Action {
        final String id, label, description, command;
        final int[] codes, modes;
        final float weight, minWidthDp, heightDp, textSp;

        Action(JSONObject json) throws JSONException {
            id = json.optString("id", null);
            label = json.getString("label");
            description = json.optString("description", null);
            command = json.optString("command", null);
            codes = numbers(json.optJSONArray("codes"), new int[0]);
            modes = numbers(json.optJSONArray("modes"), null);
            weight = number(json, "weight", 1);
            minWidthDp = number(json, "minWidthDp", 0);
            heightDp = number(json, "heightDp", 28);
            textSp = number(json, "textSp", 10);
        }
    }

    static final class Element {
        final String id, type, description, align;
        final int[] modes;
        final JSONObject position, size;
        final List<Action> buttons, center, outer;
        final Action action, ringAction;
        final float innerRadiusRatio, firstOuterActionAngle, labelScale, deadzone;

        Element(JSONObject json) throws JSONException {
            id = json.getString("id");
            type = json.getString("type");
            description = json.optString("description", null);
            align = json.optString("align", "start");
            modes = numbers(json.optJSONArray("modes"), new int[] {1, 2, 3});
            position = json.optJSONObject("position");
            size = json.getJSONObject("size");
            buttons = actions(json.optJSONArray("buttons"));
            center = actions(json.optJSONArray("center"));
            outer = actions(json.optJSONArray("outer"));
            action = optionalAction(json.optJSONObject("action"));
            ringAction = optionalAction(json.optJSONObject("ringAction"));
            innerRadiusRatio = number(json, "innerRadiusRatio", .56f);
            firstOuterActionAngle = number(json, "firstOuterActionAngle", -90);
            labelScale = number(json, "labelScale", 1);
            deadzone = number(json, "deadzone", .12f);
        }
    }

    private static List<Action> actions(JSONArray array) throws JSONException {
        List<Action> actions = new ArrayList<>();
        if (array != null)
            for (int index = 0; index < array.length(); index++) actions.add(new Action(array.getJSONObject(index)));
        return actions;
    }

    private static Action optionalAction(JSONObject json) throws JSONException {
        return json == null ? null : new Action(json);
    }

    private static int[] numbers(JSONArray array, int[] fallback) throws JSONException {
        if (array == null) return fallback;
        int[] values = new int[array.length()];
        for (int index = 0; index < array.length(); index++) values[index] = array.getInt(index);
        return values;
    }

    private static float number(JSONObject json, String name, float fallback) {
        return json == null ? fallback : (float) json.optDouble(name, fallback);
    }

    static boolean visible(int[] modes, int mode) {
        for (int candidate : modes) if (candidate == mode) return true;
        return false;
    }

    static final class Bounds {
        final int x, y, width, height;

        Bounds(float x, float y, float width, float height) {
            this.x = Math.round(x);
            this.y = Math.round(y);
            this.width = Math.round(width);
            this.height = Math.round(height);
        }
    }

    static Bounds bounds(Element element, int viewportWidth, int viewportHeight, float density) {
        JSONObject size = element.size;
        JSONObject position = element.position;
        float left = number(position, "leftDp", 0) * density;
        float top = number(position, "topDp", 0) * density;
        float availableWidth = Math.max(0, viewportWidth - left - number(position, "rightDp", 0) * density);
        float availableHeight = Math.max(0, viewportHeight - top - number(position, "bottomDp", 0) * density);
        float height = dimension(size, "height", viewportHeight, availableHeight, density);
        boolean square = "radial".equals(element.type) || "joystick".equals(element.type);
        float width;
        if (square) {
            float maxWidth = number(size, "maxWidthDp", 0) * density;
            width = Math.min(height, maxWidth > 0 ? Math.min(maxWidth, availableWidth) : availableWidth);
            height = width;
        } else {
            width = dimension(size, "width", viewportWidth, availableWidth, density);
        }
        return new Bounds(left + (availableWidth - width) * number(position, "x", 0),
            top + (availableHeight - height) * number(position, "y", 0), width, height);
    }

    private static float dimension(JSONObject size, String name, int viewport, float available, float density) {
        float fixed = number(size, name + "Dp", 0) * density;
        float value = fixed > 0 ? fixed : number(size, name + "Percent", 0) * viewport;
        float max = number(size, name.equals("width") ? "maxWidthDp" : "maxHeightDp", 0) * density;
        return Math.max(0, Math.min(value + number(size, name + "OffsetDp", 0) * density,
            max > 0 ? Math.min(max, available) : available));
    }
}

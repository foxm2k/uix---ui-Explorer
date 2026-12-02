import java.awt.BorderLayout;
import java.awt.Component;
import java.awt.Container;
import java.awt.EventQueue;
import java.awt.FlowLayout;
import java.awt.GraphicsConfiguration;
import java.awt.GridLayout;
import java.awt.Point;
import java.awt.Rectangle;
import java.awt.geom.AffineTransform;
import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;
import javax.accessibility.Accessible;
import javax.accessibility.AccessibleContext;
import javax.swing.BorderFactory;
import javax.swing.ButtonGroup;
import javax.swing.JButton;
import javax.swing.JCheckBox;
import javax.swing.JComboBox;
import javax.swing.JComponent;
import javax.swing.JFrame;
import javax.swing.JLabel;
import javax.swing.JList;
import javax.swing.JPanel;
import javax.swing.JRadioButton;
import javax.swing.JScrollPane;
import javax.swing.JTabbedPane;
import javax.swing.JTextField;
import javax.swing.JToggleButton;
import javax.swing.SwingUtilities;

/**
 * Swing TestApp of Uix (S17, SPEC-PHASE3 §8): named Swing controls in nested panels, two buttons with the same name in different
 * named panels, an unnamed text field next to a label, a hidden tab. Controlled over stdin (one command per line):
 * <ul>
 * <li>{@code bounds}: prints {@code BOUNDS<TAB>name<TAB>x<TAB>y<TAB>w<TAB>h} in physical (device) pixels for every showing component
 * with an accessible name, then {@code END}.</li>
 * <li>{@code freeze <ms>}: blocks the event dispatch thread ({@code FROZEN} before, {@code THAWED} after).</li>
 * <li>{@code remove <name>}: removes the component with that accessible name ({@code REMOVED}).</li>
 * <li>{@code exit}, or the end of stdin: exits (a test that dies never leaves a JVM behind).</li>
 * </ul>
 * Arguments: {@code --title T}, {@code --position x,y} (logical pixels), {@code --topmost}. Prints {@code READY} when the window is
 * shown. The Access Bridge is enabled per JVM by the test ({@code -Djavax.accessibility.assistive_technologies=...}), never globally.
 */
public final class UixSwingTestApp {
    private static JFrame frame;

    public static void main(String[] args) throws Exception {
        String title = "Uix Swing TestApp";
        int x = 140;
        int y = 520;
        boolean topmost = false;
        for (int i = 0; i < args.length; i++) {
            switch (args[i]) {
                case "--title" -> title = args[++i];
                case "--position" -> {
                    String[] parts = args[++i].split(",");
                    x = Integer.parseInt(parts[0].trim());
                    y = Integer.parseInt(parts[1].trim());
                }
                case "--topmost" -> topmost = true;
                default -> { }
            }
        }

        final String windowTitle = title;
        final int left = x;
        final int top = y;
        final boolean onTop = topmost;
        SwingUtilities.invokeAndWait(() -> {
            frame = build(windowTitle);
            frame.setLocation(left, top);
            frame.setAlwaysOnTop(onTop);
            frame.setVisible(true);
        });
        EventQueue.invokeLater(() -> reply("READY"));
        readCommands();
    }

    private static JFrame build(String title) {
        JFrame window = new JFrame(title);
        window.setDefaultCloseOperation(JFrame.EXIT_ON_CLOSE);
        window.setSize(560, 400);

        JLabel status = new JLabel("Status: bereit");

        // Kunde: labelled fields (labelFor), a check box and "Speichern".
        JPanel customer = titled("Kunde", new GridLayout(0, 2, 4, 4));
        JTextField firstName = new JTextField(12);
        customer.add(labelFor("Vorname:", firstName));
        customer.add(firstName);
        JTextField lastName = new JTextField(12);
        customer.add(labelFor("Nachname:", lastName));
        customer.add(lastName);
        customer.add(new JCheckBox("Newsletter"));
        customer.add(new JButton("Speichern"));

        // Lieferant: the second "Speichern", a combo box and radio buttons.
        JPanel supplier = titled("Lieferant", new GridLayout(0, 2, 4, 4));
        JTextField company = new JTextField(12);
        supplier.add(labelFor("Firma:", company));
        supplier.add(company);
        JComboBox<String> country = new JComboBox<>(new String[] {"Deutschland", "Österreich", "Schweiz"});
        country.getAccessibleContext().setAccessibleName("Land");
        supplier.add(country);
        JRadioButton express = new JRadioButton("Express");
        JRadioButton standard = new JRadioButton("Standard", true);
        ButtonGroup shipping = new ButtonGroup();
        shipping.add(express);
        shipping.add(standard);
        JPanel radios = new JPanel(new FlowLayout(FlowLayout.LEFT, 2, 0));
        radios.add(express);
        radios.add(standard);
        supplier.add(radios);
        supplier.add(new JButton("Speichern"));

        // Nested panels with a button deep inside, and an unnamed field to the right of a plain label (no labelFor).
        JPanel inner = named("Innen", new FlowLayout());
        inner.add(new JButton("Tief"));
        JPanel middle = named("Mitte", new FlowLayout());
        middle.add(inner);
        JPanel outer = named("Außen", new FlowLayout());
        outer.add(middle);
        outer.add(new JLabel("Ort:"));
        outer.add(new JTextField(10));

        JPanel general = new JPanel(new GridLayout(0, 1, 4, 4));
        general.add(customer);
        general.add(supplier);
        general.add(outer);

        JPanel advanced = new JPanel(new BorderLayout());
        JList<String> invoices = new JList<>(new String[] {"Rechnung 2023", "Rechnung 2024", "Rechnung 2025"});
        invoices.getAccessibleContext().setAccessibleName("Rechnungen");
        advanced.add(new JScrollPane(invoices), BorderLayout.CENTER);
        advanced.add(new JToggleButton("Details"), BorderLayout.SOUTH);

        JTabbedPane tabs = new JTabbedPane();
        tabs.getAccessibleContext().setAccessibleName("Bereiche");
        tabs.addTab("Allgemein", general);
        tabs.addTab("Erweitert", advanced);

        JPanel buttons = new JPanel(new FlowLayout(FlowLayout.RIGHT));
        buttons.add(new JButton("Entfernbar"));
        buttons.add(new JButton("OK"));
        buttons.add(new JButton("Abbrechen"));

        window.getContentPane().add(status, BorderLayout.NORTH);
        window.getContentPane().add(tabs, BorderLayout.CENTER);
        window.getContentPane().add(buttons, BorderLayout.SOUTH);
        return window;
    }

    private static JPanel titled(String title, java.awt.LayoutManager layout) {
        JPanel panel = new JPanel(layout);
        panel.setBorder(BorderFactory.createTitledBorder(title));
        panel.getAccessibleContext().setAccessibleName(title);
        return panel;
    }

    private static JPanel named(String name, java.awt.LayoutManager layout) {
        JPanel panel = new JPanel(layout);
        panel.getAccessibleContext().setAccessibleName(name);
        return panel;
    }

    private static JLabel labelFor(String text, JComponent field) {
        JLabel label = new JLabel(text);
        label.setLabelFor(field);
        return label;
    }

    private static void readCommands() throws Exception {
        BufferedReader in = new BufferedReader(new InputStreamReader(System.in, StandardCharsets.UTF_8));
        String line;
        while ((line = in.readLine()) != null) {
            String command = line.trim();
            if (command.equals("exit")) {
                break;
            } else if (command.equals("bounds")) {
                SwingUtilities.invokeAndWait(() -> {
                    report(frame);
                    reply("END");
                });
            } else if (command.startsWith("freeze ")) {
                long millis = Long.parseLong(command.substring(7).trim());
                EventQueue.invokeLater(() -> {
                    reply("FROZEN");
                    try {
                        Thread.sleep(millis);
                    } catch (InterruptedException e) {
                        Thread.currentThread().interrupt();
                    }
                    reply("THAWED");
                });
            } else if (command.startsWith("remove ")) {
                String name = command.substring(7).trim();
                SwingUtilities.invokeAndWait(() -> {
                    Component target = find(frame, name);
                    if (target != null && target.getParent() != null) {
                        Container parent = target.getParent();
                        parent.remove(target);
                        parent.revalidate();
                        parent.repaint();
                    }
                    reply(target != null ? "REMOVED" : "NOTFOUND");
                });
            }
        }

        System.exit(0);
    }

    private static Component find(Component component, String name) {
        if (component instanceof Accessible accessible) {
            AccessibleContext context = accessible.getAccessibleContext();
            if (context != null && name.equals(context.getAccessibleName())) {
                return component;
            }
        }

        if (component instanceof Container container) {
            for (Component child : container.getComponents()) {
                Component found = find(child, name);
                if (found != null) {
                    return found;
                }
            }
        }

        return null;
    }

    /** Physical pixels: user space → device space of the component's screen (origin kept, size scaled; JDK 9+ on Windows). */
    private static void report(Component component) {
        if (component.isShowing() && component instanceof Accessible accessible) {
            AccessibleContext context = accessible.getAccessibleContext();
            String name = context != null ? context.getAccessibleName() : null;
            if (name != null && !name.isEmpty()) {
                GraphicsConfiguration gc = component.getGraphicsConfiguration();
                AffineTransform tx = gc.getDefaultTransform();
                Rectangle screen = gc.getBounds();
                Point p = component.getLocationOnScreen();
                double left = screen.x + (p.x - screen.x) * tx.getScaleX();
                double top = screen.y + (p.y - screen.y) * tx.getScaleY();
                double right = left + component.getWidth() * tx.getScaleX();
                double bottom = top + component.getHeight() * tx.getScaleY();
                int x = (int) Math.floor(left);
                int y = (int) Math.floor(top);
                reply("BOUNDS\t" + name + "\t" + x + "\t" + y + "\t" + ((int) Math.ceil(right) - x) + "\t" + ((int) Math.ceil(bottom) - y));
            }
        }

        if (component instanceof Container container) {
            for (Component child : container.getComponents()) {
                report(child);
            }
        }
    }

    private static synchronized void reply(String line) {
        System.out.println(line);
        System.out.flush();
    }
}

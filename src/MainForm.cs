using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;

namespace BenjiBuilds.Launcher
{
    public class MainForm : Form
    {
        private readonly Color background =
            Color.FromArgb(20, 20, 24);

        private readonly Color sidebarColor =
            Color.FromArgb(15, 15, 19);

        private readonly Color cardColor =
            Color.FromArgb(35, 35, 43);

        private readonly Color accent =
            Color.FromArgb(105, 85, 235);

        private Panel sidebar;
        private Panel content;
        private ProductCatalogue catalogue;
        private string catalogueError;
        private ManagedLifecycle lifecycle;
        private ManagedLifecycle Lifecycle { get { if (lifecycle == null) lifecycle = new ManagedLifecycle(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BenjiBuilds", "Launcher")); return lifecycle; } }

        public MainForm()
        {
            Text = "Benji Builds Launcher";
            Size = new Size(1100, 750);
            MinimumSize = new Size(950, 650);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = background;
            ForeColor = Color.White;
            Font = new Font("Segoe UI", 10);

            LoadCatalogue();
            BuildInterface();
            ShowHome();
        }

        private void LoadCatalogue()
        {
            try
            {
                string path = Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "catalogue", "products.json");

                catalogue = CatalogueEngine.Load(path);
            }
            catch (Exception ex)
            {
                catalogueError = ex.Message;
            }
        }

        private void BuildInterface()
        {
            sidebar = new Panel();
            sidebar.Dock = DockStyle.Left;
            sidebar.Width = 220;
            sidebar.BackColor = sidebarColor;

            content = new Panel();
            content.Dock = DockStyle.Fill;
            content.BackColor = background;
            content.AutoScroll = true;

            Controls.Add(content);
            Controls.Add(sidebar);

            PictureBox logo = new PictureBox();
            logo.Location = new Point(50, 20);
            logo.Size = new Size(120, 120);
            logo.SizeMode = PictureBoxSizeMode.Zoom;

            string logoPath = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "resources", "BenjiBuilds.png");

            if (File.Exists(logoPath))
            {
                using (Image image = Image.FromFile(logoPath))
                    logo.Image = new Bitmap(image);
            }

            sidebar.Controls.Add(logo);

            Label brand = new Label();
            brand.Text = "BENJI BUILDS";
            brand.Font = new Font(
                "Segoe UI", 16, FontStyle.Bold);
            brand.TextAlign = ContentAlignment.MiddleCenter;
            brand.Location = new Point(0, 145);
            brand.Size = new Size(220, 40);
            sidebar.Controls.Add(brand);

            AddNavigation("Home", 210, ShowHome);
            AddNavigation("Catalogue", 260, ShowCatalogue);

            AddNavigation("My Apps", 310, ShowInstalled);
            AddNavigation("Updates", 360, ShowInstalled);
            AddNavigation("Account", 410, delegate
            {
                ShowPlaceholder(
                    "Account",
                    "Account and licensing services are not connected.");
            });

            AddNavigation("Settings", 460, delegate
            {
                ShowPlaceholder(
                    "Settings",
                    "Launcher preferences will be added later.");
            });

            Label version = new Label();
            version.Text = "v0.1.0 - Development Preview";
            version.Font = new Font("Segoe UI", 8);
            version.ForeColor = Color.Gray;
            version.Dock = DockStyle.Bottom;
            version.Height = 40;
            version.TextAlign = ContentAlignment.MiddleCenter;
            sidebar.Controls.Add(version);
        }

        private void AddNavigation(
            string title, int y, Action action)
        {
            Button button = new Button();
            button.Text = title;
            button.Location = new Point(12, y);
            button.Size = new Size(196, 44);
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = cardColor;
            button.BackColor = sidebarColor;
            button.ForeColor = Color.White;
            button.TextAlign = ContentAlignment.MiddleLeft;
            button.Padding = new Padding(15, 0, 0, 0);
            button.Cursor = Cursors.Hand;

            button.Click += delegate
            {
                action();
            };

            sidebar.Controls.Add(button);
        }

        private void ClearContent()
        {
            while (content.Controls.Count > 0)
                content.Controls[0].Dispose();

            content.AutoScrollPosition = new Point(0, 0);
        }

        private void AddHeading(
            string title, string subtitle)
        {
            Label heading = new Label();
            heading.Text = title;
            heading.Font = new Font(
                "Segoe UI", 24, FontStyle.Bold);
            heading.Location = new Point(30, 25);
            heading.Size = new Size(650, 50);
            content.Controls.Add(heading);

            Label description = new Label();
            description.Text = subtitle;
            description.ForeColor = Color.Silver;
            description.Location = new Point(33, 85);
            description.Size = new Size(650, 50);
            content.Controls.Add(description);
        }

        private void ShowHome()
        {
            ClearContent();

            AddHeading(
                "Welcome to Benji Builds",
                "Independent software. Built for creators.");

            Label featured = new Label();
            featured.Text = "Featured Applications";
            featured.Font = new Font(
                "Segoe UI", 15, FontStyle.Bold);
            featured.Location = new Point(30, 145);
            featured.Size = new Size(650, 35);
            content.Controls.Add(featured);

            DisplayProducts(195);
        }

        private void ShowCatalogue()
        {
            ClearContent();

            AddHeading(
                "Application Catalogue",
                "Discover software developed by Benji Builds.");

            DisplayProducts(145);
        }

        private void DisplayProducts(int startY)
        {
            if (catalogue == null)
            {
                Label error = new Label();
                error.Text = "Catalogue unavailable: " +
                    catalogueError;
                error.ForeColor = Color.OrangeRed;
                error.Location = new Point(30, startY);
                error.Size = new Size(650, 80);
                content.Controls.Add(error);
                return;
            }

            int y = startY;

            foreach (Product product in catalogue.products)
            {
                AddProductCard(product, y);
                y += 145;
            }
        }

        private void AddProductCard(Product product, int y)
        {
            Panel card = new Panel();
            card.Location = new Point(30, y);
            card.Size = new Size(
                Math.Max(620, content.ClientSize.Width - 65),
                130);

            card.Anchor = AnchorStyles.Top |
                AnchorStyles.Left | AnchorStyles.Right;

            card.BackColor = cardColor;

            Label name = new Label();
            name.Text = product.name;
            name.Font = new Font(
                "Segoe UI", 16, FontStyle.Bold);
            name.Location = new Point(20, 12);
            name.Size = new Size(420, 35);
            card.Controls.Add(name);

            Label description = new Label();
            description.Text = product.description;
            description.ForeColor = Color.Silver;
            description.Location = new Point(22, 50);
            description.Size = new Size(
                card.Width - 210, 45);

            description.Anchor = AnchorStyles.Top |
                AnchorStyles.Left | AnchorStyles.Right;

            card.Controls.Add(description);

            Label status = new Label();
            status.Text = product.status;
            status.ForeColor = Color.FromArgb(165, 150, 255);
            status.Location = new Point(22, 100);
            status.Size = new Size(300, 22);
            card.Controls.Add(status);

            Button details = CreateActionButton(
                "View Details", 135);

            details.Location = new Point(
                card.Width - 155, 45);

            details.Anchor = AnchorStyles.Top |
                AnchorStyles.Right;

            details.Click += delegate
            {
                ShowProduct(product);
            };

            card.Controls.Add(details);
            content.Controls.Add(card);
        }

        private Button CreateActionButton(
            string title, int width)
        {
            Button button = new Button();
            button.Text = title;
            button.Size = new Size(width, 40);
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.BackColor = accent;
            button.ForeColor = Color.White;
            button.Cursor = Cursors.Hand;
            return button;
        }

        private void ShowProduct(Product product)
        {
            if (product.id == "voicemod-activators") { ShowActivators(); return; }
            ClearContent();

            AddHeading(product.name, product.category);

            Label description = new Label();
            description.Text = product.description;
            description.Location = new Point(33, 145);
            description.Size = new Size(620, 85);
            description.ForeColor = Color.Silver;
            content.Controls.Add(description);

            Label status = new Label();
            status.Text = "Status: " + product.status;
            status.Location = new Point(33, 245);
            status.Size = new Size(620, 30);
            content.Controls.Add(status);

            Label version = new Label();
            version.Text = "Version: " +
                (String.IsNullOrEmpty(product.version)
                    ? "Not specified" : product.version);

            version.Location = new Point(33, 285);
            version.Size = new Size(620, 30);
            content.Controls.Add(version);

            Button install = CreateActionButton(
                "Install local package", 220);

            install.Location = new Point(33, 340);
            install.Enabled = product.id == "vircap";
            install.Click += delegate { ChoosePackage(product.id, false); };
            content.Controls.Add(install);

            Button back = CreateActionButton(
                "Back to Catalogue", 180);

            back.Location = new Point(33, 405);
            back.Click += delegate
            {
                ShowCatalogue();
            };

            content.Controls.Add(back);
        }

        private void RunAction(Action action)
        {
            try { UseWaitCursor = true; action(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Operation stopped", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            finally { UseWaitCursor = false; }
        }

        private void ChoosePackage(string id, bool update)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Select a trusted extracted package containing manifest.json";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (MessageBox.Show(this, "Only use packages you trust. Package signatures are not checked in this preview. Continue?", "Local package", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                RunAction(delegate {
                    if (update) MessageBox.Show(this, "Previous version retained at: " + Lifecycle.Update(dialog.SelectedPath, id));
                    else Lifecycle.Install(dialog.SelectedPath, id);
                    ShowInstalled();
                });
            }
        }

        private void AddOperationButton(string label, int x, int y, int width, Action action)
        {
            Button button = CreateActionButton(label, width);
            button.Location = new Point(x, y);
            button.Click += delegate { RunAction(action); };
            content.Controls.Add(button);
        }

        private void ShowInstalled()
        {
            ClearContent();
            AddHeading("My Apps & Updates", "Local package preview. Removed versions are retained on disk.");
            AddOperationButton("Recover pending", 33, 135, 180, delegate { MessageBox.Show(this, Lifecycle.Recover()); ShowInstalled(); });
            RunAction(delegate {
                int y = 200;
                if (ActivatorsLifecycle.Inspect().Installed) { AddOperationButton("Voicemod Activators", 33, y, 240, ShowActivators); y += 65; }
                foreach (InstallationRecord record in Lifecycle.Installed())
                {
                    InstallationRecord item = record;
                    Label label = new Label();
                    label.Text = item.ProductName + "  " + item.Version;
                    label.Location = new Point(33, y); label.Size = new Size(620, 30);
                    content.Controls.Add(label);
                    AddOperationButton("Launch", 33, y + 35, 110, delegate { Lifecycle.Launch(item.ProductId); });
                    AddOperationButton("Update", 153, y + 35, 110, delegate { ChoosePackage(item.ProductId, true); });
                    AddOperationButton("Remove", 273, y + 35, 110, delegate {
                        if (MessageBox.Show(this, "Remove this application from the launcher? Files will be retained in quarantine.", "Confirm removal", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                        MessageBox.Show(this, "Files retained at: " + Lifecycle.Remove(item.ProductId)); ShowInstalled();
                    });
                    y += 105;
                }
            });
        }

        private void ShowActivators()
        {
            ClearContent();
            AddHeading("Voicemod Activators", "Private development preview - Stream Deck extension");
            ActivatorStatus state = ActivatorsLifecycle.Inspect();
            Label info = new Label();
            info.Location = new Point(33, 145); info.Size = new Size(620, 160);
            info.Text = "Voicemod: " + (state.Voice ? "Detected" : "Not detected") + "\r\nStream Deck: " + (state.Deck ? "Detected" : "Not detected") + "\r\nOfficial plugin: " + (state.Plugin ? "Detected" : "Not detected") + "\r\nCompatibility: " + (state.Compatible ? "Verified" : "Not verified") + "\r\nStatus: " + (state.Installed ? (state.Active ? "Active" : "Installed / inactive") : "Not installed") + "\r\n" + state.Detail;
            content.Controls.Add(info);
            CheckBox active = new CheckBox(); active.Text = "Activate Voicemod Activators"; active.Location = new Point(33, 320); active.Size = new Size(350, 35); active.Checked = state.Active;
            active.Enabled = state.Installed && state.Restorable && (state.Active || (state.Voice && state.Deck && state.Compatible));
            active.CheckedChanged += delegate { bool desired = active.Checked; RunAction(delegate { ActivatorsLifecycle.SetActive(desired); }); ShowActivators(); };
            content.Controls.Add(active);
            Button install = CreateActionButton(state.Installed ? "Uninstall" : "Install", 180); install.Location = new Point(33, 370);
            install.Enabled = state.Installed ? state.Restorable : state.Voice && state.Deck && state.Plugin && state.Compatible;
            install.Click += delegate { if (MessageBox.Show(this, "Close Stream Deck completely before continuing. Proceed?", "Voicemod Activators", MessageBoxButtons.YesNo) != DialogResult.Yes) return; RunAction(delegate { if(state.Installed) ActivatorsLifecycle.Uninstall(); else ActivatorsLifecycle.Install(); }); ShowActivators(); };
            content.Controls.Add(install);
            AddOperationButton("Refresh", 230, 370, 120, ShowActivators);
            AddOperationButton("Back to Catalogue", 33, 430, 180, ShowCatalogue);
        }

        private void ShowPlaceholder(
            string title, string message)
        {
            ClearContent();
            AddHeading(title, message);
        }
    }
}

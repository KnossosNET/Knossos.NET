using Knossos.NET.ViewModels;
using System.Threading.Tasks;

namespace Knossos.NET.Views
{
    public partial class ModPropertiesView : KnossosWindow
    {
        private ModPropertiesViewModel? model;

        public ModPropertiesView()
        {
            InitializeComponent();
            DataContextChanged += (_, _) =>
            {
                model?.DetachView(this);
                model = DataContext as ModPropertiesViewModel;
                model?.AttachView(this);
            };
            Closed += (_, _) =>
            {
                var closedModel = model;
                model = null;
                DataContext = null;
                closedModel?.DetachView(this);
            };
        }

        protected override Task<bool> OnClosingAsync()
        {
            if (model?.IsSubmitting == true) return Task.FromResult(false);
            if (model?.IsModalOpen == true) { model.CloseModalCommand.Execute(null); return Task.FromResult(false); }
            model?.SaveOptions();
            return Task.FromResult(model?.SaveIngameSettings(closing: true) ?? true);
        }
    }
}

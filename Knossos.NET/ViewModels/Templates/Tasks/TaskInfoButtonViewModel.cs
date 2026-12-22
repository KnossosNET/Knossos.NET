using CommunityToolkit.Mvvm.ComponentModel;
using System.Linq;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskInfoButtonViewModel : ViewModelBase
    {
        private readonly TaskViewModel tasks;
        [ObservableProperty] internal int taskNumber;
        [ObservableProperty] internal string tooltip = "Open task list";
        [ObservableProperty] internal bool animate;

        public TaskInfoButtonViewModel(TaskViewModel tasks)
        {
            this.tasks = tasks;
            tasks.TaskList.CollectionChanged += (_, _) => Update();
            tasks.ActivityChanged += Update;
            Update();
        }

        private void Update()
        {
            TaskNumber = tasks.TaskList.Count;
            Animate = !tasks.IsSafeState();
            var active = tasks.TaskList.Where(task => !task.IsFinished).Select(task => task.Name).ToArray();
            Tooltip = active.Length == 0 ? "Open task list" : "Open task list\n\n" + string.Join("\n", active);
        }
    }
}

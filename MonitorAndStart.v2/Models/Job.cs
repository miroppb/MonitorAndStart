using MonitorAndStart.v2.Data;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace MonitorAndStart.v2
{
	public abstract class Job : INotifyPropertyChanged
	{
		public event PropertyChangedEventHandler? PropertyChanged;

		protected void RaisePropertyChanged([CallerMemberName] string? name = null)
		{
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
		}

		public int Id { get; set; }
		private bool _Enabled;
		public bool Enabled
		{
			get => _Enabled;
			set
			{
				_Enabled = value;
				MainDataProvider mainData = new();
				mainData.UpdateJob(this);
				RaisePropertyChanged();
			}
		}

        private bool _isRunning;
		public bool IsRunning
		{
			get => _isRunning;
			set
			{
				if (_isRunning == value) return;
				_isRunning = value;
				RaisePropertyChanged();
			}
		}

		public abstract int TypeOfJob { get; }
		public abstract Task ExecuteJob(bool force);
		public string Name { get; set; } = string.Empty;
		public bool CompletedSuccess = false;
		public new abstract string ToString { get; }
	}
}

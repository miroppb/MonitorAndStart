using MonitorAndStart.v3.Models;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Data
{
    public interface IJobRepository
    {
        Task<IReadOnlyList<Job>> GetAllAsync(string pcName);
        Task<int> InsertAsync(Job job);
        Task<bool> UpdateAsync(Job job);
        Task<bool> DeleteAsync(int jobId);
    }

    public interface IWorkflowRepository
    {
        Task<IReadOnlyList<Workflow>> GetAllAsync(string pcName);
        Task<Workflow?> GetAsync(int id);
        Task<int> InsertAsync(Workflow workflow);
        Task<bool> UpdateAsync(Workflow workflow);
        Task<bool> DeleteAsync(int workflowId, bool deleteUnusedJobs);
    }

    public interface ISettingsRepository
    {
        Task<Settings?> GetAsync(string pcName);
        Task<Settings?> SaveAsync(Settings settings);
    }
}
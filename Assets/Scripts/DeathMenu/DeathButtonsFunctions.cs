using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
public class DeathButtonsFunctions : MonoBehaviour
{
    public void Restart()
    {
        Time.timeScale = 1f;
        string currentSceneName = SceneManager.GetActiveScene().name;
        SceneManager.LoadScene(currentSceneName);
        
    }

    public void BackToMainMenu()
    {
        Time.timeScale = 1f;
        if (SceneManager.GetActiveScene().name == "Roguelike")
        {
            // Roguelike keeps permanent upgrades; only mushrooms and carried items are run loot.
            PlayerRunData.EnsureInstance().ResetRunLoot();
        }
        else
        {
            PlayerPrefs.DeleteAll();
        }
        SceneManager.LoadScene("Intro");
    }
}

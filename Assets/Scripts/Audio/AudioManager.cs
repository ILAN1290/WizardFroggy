using UnityEngine.Audio;
using UnityEngine;

public class AudioManager : MonoBehaviour
{
    
    public static AudioManager instance;

    [SerializeField] private AudioSource soundObject;
    private void Awake()
    {
        if(instance == null)
        {
            instance = this;
        }
    }
    public void PlaySoundFXClip(AudioClip clip, Transform spawnTransform, float volume)
    {
        //ñîçäàåì îáúåêò 
        AudioSource audioSource = Instantiate(soundObject, spawnTransform.position, Quaternion.identity);
        //íàçíà÷àåì êëèï
        audioSource.clip = clip;
        //íàçíà÷àåì ãðîìêîñòü
        audioSource.volume = volume;
        //ïðîèãðûâàåì çâóê
        audioSource.Play();
        //ïðîäîëæèòåëüíîñòü êëèïà
        float clipLength = audioSource.clip.length;
        //óíè÷òîæàåì îáúåêò 
        Destroy(audioSource.gameObject, clipLength);
    }
    public void PlaySoundFXClip(AudioClip clip, Transform spawnTransform, float volume, float duration)
    {
        //ñîçäàåì îáúåêò 
        AudioSource audioSource = Instantiate(soundObject, spawnTransform.position, Quaternion.identity);
        //íàçíà÷àåì êëèï
        audioSource.clip = clip;
        //íàçíà÷àåì ãðîìêîñòü
        audioSource.volume = volume;
        //ïðîèãðûâàåì çâóê
        audioSource.Play();
        //ïðîäîëæèòåëüíîñòü êëèïà
        float clipLength = duration;
        //óíè÷òîæàåì îáúåêò 
        Destroy(audioSource.gameObject, clipLength);
    }

    // Starts a loop that the caller can stop when the ability ends.
    public AudioSource StartLoopSound(AudioClip clip, Transform spawnTransform, float volume)
    {
        if (clip == null || soundObject == null || spawnTransform == null)
            return null;

        AudioSource audioSource = Instantiate(soundObject, spawnTransform.position, Quaternion.identity);
        audioSource.transform.SetParent(spawnTransform, true);
        audioSource.clip = clip;
        audioSource.volume = volume;
        audioSource.loop = true;
        audioSource.Play();
        return audioSource;
    }

    public void StopLoopSound(AudioSource audioSource)
    {
        if (audioSource == null)
            return;

        audioSource.Stop();
        Destroy(audioSource.gameObject);
    }

    public void PlayLoopSound(AudioClip clip, Transform spawnTransform, float volume, float duration)
    {
        //ñîçäàåì îáúåêò 
        AudioSource audioSource = Instantiate(soundObject, spawnTransform.position, Quaternion.identity);
        //íàçíà÷àåì êëèï
        audioSource.clip = clip;
        //íàçíà÷àåì ãðîìêîñòü
        audioSource.volume = volume;
        //ïðîèãðûâàåì çâóê
        audioSource.Play();
        //çàöèêëèâàåì
        audioSource.loop = true;
        //ïðîäîëæèòåëüíîñòü êëèïà
        float clipLength = duration;
        //óíè÷òîæàåì îáúåêò 
        Destroy(audioSource.gameObject, clipLength);
    }





}
